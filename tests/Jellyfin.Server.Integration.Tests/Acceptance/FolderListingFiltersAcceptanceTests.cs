using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Which items a library lists, without recursion, under each filter the server applies to the
/// listing itself: liked, disliked, favorite or liked, resumable, played and unplayed (folders by
/// their contents, a movie by any of its versions), overview, IMDb, TMDb and TVDB ids, a parental
/// rating, studio and genre ids, a lowest critic rating, a premiere date range, a
/// season number, folders or not, and virtual items or not.
/// </summary>
/// <remarks>
/// The files are not real media; the metadata is set through the item editor, each value on the
/// edge of the filters that test it.
/// </remarks>
public sealed class FolderListingFiltersAcceptanceTests : IClassFixture<FolderListingFiltersAcceptanceTests.FolderListingFiltersFactory>
{
    private const string Suite = "FolderListingFilters";

    private readonly FolderListingFiltersFactory _factory;

    public FolderListingFiltersAcceptanceTests(FolderListingFiltersFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task FolderListingFilters_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "folderlisting-" + Path.GetFileName(_factory.Root));
        foreach (var file in new[]
        {
            "Alpha (2001)/Alpha (2001).mkv",
            "Beta (2002)/Beta (2002).mkv",
            "Gamma (2003)/Gamma (2003).mkv",
            "Delta (2004)/Delta (2004).mkv",
            "Film (2000)/Film (2000) - 1080p.mkv",
            "Film (2000)/Film (2000) - 720p.mkv",
            "Box/Inner (2005)/Inner (2005).mkv",
            "Shelf/Other (2006)/Other (2006).mkv",
        })
        {
            OfflineLibraries.Write(root, file);
        }

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Listed Movies", "movies", root);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var library = JsonNode.Parse(await client.GetStringAsync($"/UserViews?userId={user}", token))!["Items"]!.AsArray().First(v => v!["Name"]!.ToString() == "Listed Movies")!["Id"]!.GetValue<string>();
        var all = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&parentId={library}&fields=Path&enableImages=false", token))!["Items"]!.AsArray().OfType<JsonObject>().ToList();
        string ByName(string name) => all.First(i => i["Name"]!.GetValue<string>() == name || i["Name"]!.GetValue<string>().StartsWith(name + " (", StringComparison.Ordinal))["Id"]!.GetValue<string>();
        var version720 = JsonNode.Parse(await client.GetStringAsync($"/Items/{ByName("Film")}?userId={user}", token))!["MediaSources"]!.AsArray()
            .First(s => s!["Path"]!.GetValue<string>().EndsWith("720p.mkv", StringComparison.Ordinal))!["Id"]!.GetValue<string>();

        await EditAsync("Alpha", dto =>
        {
            dto["Overview"] = "An overview.";
            dto["ProviderIds"] = new JsonObject { ["Imdb"] = "tt0000001" };
            dto["OfficialRating"] = "PG-13";
            dto["Studios"] = new JsonArray(new JsonObject { ["Name"] = "Studio One" });
            dto["Genres"] = new JsonArray("Drama");
            dto["CriticRating"] = 70;
            dto["IndexNumber"] = 1;
            dto["ParentIndexNumber"] = 1;
            dto["PremiereDate"] = "2001-01-01T00:00:00.0000000Z";
        });
        await EditAsync("Beta", dto =>
        {
            dto["ProviderIds"] = new JsonObject { ["Tmdb"] = "2" };
            dto["CustomRating"] = "Family";
            dto["Studios"] = new JsonArray(new JsonObject { ["Name"] = "Studio Two" });
            dto["Genres"] = new JsonArray("Comedy");
            dto["CriticRating"] = 80;
            dto["IndexNumber"] = 2;
            dto["ParentIndexNumber"] = 2;
            dto["PremiereDate"] = "2002-06-01T00:00:00.0000000Z";
        });
        await EditAsync("Gamma", dto =>
        {
            dto["ProviderIds"] = new JsonObject { ["Tvdb"] = "3" };
            dto["CriticRating"] = 60;
            dto["IndexNumber"] = 3;
            dto["PremiereDate"] = "2000-06-01T00:00:00.0000000Z";
        });

        foreach (var (route, body) in new[]
        {
            ($"/UserItems/{ByName("Alpha")}/Rating?userId={user}&likes=true", (string?)null),
            ($"/UserItems/{ByName("Delta")}/Rating?userId={user}&likes=false", null),
            ($"/UserFavoriteItems/{ByName("Beta")}?userId={user}", null),
            ($"/UserItems/{ByName("Gamma")}/UserData?userId={user}", "{\"PlaybackPositionTicks\":300000000}"),
            ($"/UserPlayedItems/{ByName("Inner")}?userId={user}", null),
            ($"/UserItems/{version720}/UserData?userId={user}", "{\"Played\":true}"),
        })
        {
            using var content = body is null ? null : new StringContent(body, Encoding.UTF8, "application/json");
            using var response = await client.PostAsync(new Uri(route, UriKind.Relative), content, token);
            recorder.Note($"{route.Split('?')[0].Split('/')[1]}: {(int)response.StatusCode}");
        }

        var studioOne = await IdAsync("/Studios", "Studio One");
        var studioTwo = await IdAsync("/Studios", "Studio Two");
        var drama = await IdAsync("/Genres", "Drama");
        var comedy = await IdAsync("/Genres", "Comedy");

        await ListAsync("everything", string.Empty);
        await ListAsync("liked", "filters=Likes");
        await ListAsync("disliked", "filters=Dislikes");
        await ListAsync("favorite or liked", "filters=IsFavoriteOrLikes");
        await ListAsync("favorite", "isFavorite=true");
        await ListAsync("not favorite", "isFavorite=false");
        await ListAsync("resumable", "filters=IsResumable");
        await ListAsync("played", "filters=IsPlayed");
        await ListAsync("unplayed", "filters=IsUnplayed");
        await ListAsync("with an overview", "hasOverview=true");
        await ListAsync("without an overview", "hasOverview=false");
        await ListAsync("with an IMDb id", "hasImdbId=true");
        await ListAsync("without an IMDb id", "hasImdbId=false");
        await ListAsync("with a TMDb id", "hasTmdbId=true");
        await ListAsync("without a TMDb id", "hasTmdbId=false");
        await ListAsync("with a TVDB id", "hasTvdbId=true");
        await ListAsync("without a TVDB id", "hasTvdbId=false");
        await ListAsync("with a parental rating", "hasParentalRating=true");
        await ListAsync("without a parental rating", "hasParentalRating=false");
        await ListAsync("from either studio", $"studioIds={studioOne},{studioTwo}");
        await ListAsync("from studio one", $"studioIds={studioOne}");
        await ListAsync("in either genre", $"genreIds={drama},{comedy}");
        await ListAsync("in drama or an unknown genre", $"genreIds={Guid.NewGuid():N},{drama}");
        await ListAsync("rated PG-13", "officialRatings=PG-13");
        await ListAsync("critic rating 70 or more", "minCriticRating=70");
        await ListAsync("premiered 2001-01-01 or later", "minPremiereDate=2001-01-01T00:00:00Z");
        await ListAsync("premiered 2001-01-01 or earlier", "maxPremiereDate=2001-01-01T00:00:00Z");
        await ListAsync("season 1", "parentIndexNumber=1");
        await ListAsync("folders", "filters=IsFolder");
        await ListAsync("not folders", "filters=IsNotFolder");
        await ListAsync("virtual", "locationTypes=Virtual");
        await ListAsync("not virtual", "excludeLocationTypes=Virtual");

        recorder.Verify(Suite, "folder-listing-filters");

        async Task EditAsync(string name, Action<JsonObject> change)
        {
            var id = ByName(name);
            var dto = JsonNode.Parse(await client.GetStringAsync($"/Items/{id}?userId={user}", token))!.AsObject();
            change(dto);
            using var content = new StringContent(dto.ToJsonString(), Encoding.UTF8, "application/json");
            using var response = await client.PostAsync(new Uri($"/Items/{id}", UriKind.Relative), content, token);
            recorder.Note($"edit {name}: {(int)response.StatusCode}");
        }

        async Task<string> IdAsync(string route, string name)
            => JsonNode.Parse(await client.GetStringAsync($"{route}/{Uri.EscapeDataString(name)}?userId={user}", token))!["Id"]!.GetValue<string>();

        async Task ListAsync(string title, string filter)
        {
            using var response = await client.GetAsync(new Uri($"/Items?userId={user}&parentId={library}&recursive=false&sortBy=SortName&enableImages=false&{filter}", UriKind.Relative), token);
            var names = response.IsSuccessStatusCode
                ? string.Join(", ", JsonNode.Parse(await response.Content.ReadAsStringAsync(token))!["Items"]!.AsArray().Select(i => i!["Name"]!.ToString()))
                : string.Empty;
            recorder.Note($"{title}: {(int)response.StatusCode} [{names}]");
        }
    }

#pragma warning disable CA1034 // Nested types should not be visible: the fixture belongs to this suite alone.
    /// <summary>
    /// The acceptance server of this suite alone, as it marks items played, liked and favorite.
    /// </summary>
    public sealed class FolderListingFiltersFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034
}
