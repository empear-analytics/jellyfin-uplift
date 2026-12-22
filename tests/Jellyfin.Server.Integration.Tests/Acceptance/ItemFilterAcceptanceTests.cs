using System;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Acceptance tests for the less used filters of item queries, and for the parental controls of
/// a user's policy (maximum rating, unrated items, blocked and allowed tags) on the same queries.
/// </summary>
/// <remarks>
/// A class of its own, on the shared library. Each query is noted as its total and the names it
/// returns, sorted, to keep the recordings short. Set JELLYFIN_ACCEPTANCE_RECORD=1 to (re)record.
/// </remarks>
[TestCaseOrderer(typeof(OrdinalTestCaseOrderer))]
public sealed class ItemFilterAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "ItemFilters";

    private readonly AcceptanceApplicationFactory _factory;

    public ItemFilterAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task A_Filters_MatchRecording()
    {
        var library = await AcceptanceLibrary.GetAsync(_factory);
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var user = library.UserId.ToString("N");
        var series = library.Series.Id.ToString("N");
        var movie = library.Movies[0].Id.ToString("N");
        var items = $"/Items?userId={user}&recursive=true";

        var queries = new[]
        {
            "&excludeItemTypes=Movie&includeItemTypes=Movie,Series",
            "&includeItemTypes=Episode&minIndexNumber=2",
            "&includeItemTypes=Movie&minOfficialRating=R",
            "&includeItemTypes=Movie&minOfficialRating=PG&maxOfficialRating=PG-13",
            "&includeItemTypes=Movie,Series,Episode&hasParentalRating=false",
            "&includeItemTypes=Movie,Series,Episode&hasParentalRating=true",
            "&includeItemTypes=Movie&hasOfficialRating=true",
            "&includeItemTypes=Movie,Series&hasImdbId=true",
            "&includeItemTypes=Movie,Series&hasImdbId=false",
            "&includeItemTypes=Movie,Series&hasTmdbId=true",
            "&includeItemTypes=Movie,Series&hasTvdbId=false",
            "&includeItemTypes=Movie&minCriticRating=10",
            "&includeItemTypes=Movie&minPremiereDate=2024-06-01T00:00:00Z",
            "&includeItemTypes=Movie&minDateLastSavedForUser=2000-01-01T00:00:00Z",
            "&searchTerm=Movie%25",
            "&searchTerm=Mov_e",
            "&searchTerm=%5BMovie%5D",
            "&includeItemTypes=Movie&audioLanguages=eng,fre",
            "&includeItemTypes=Movie&subtitleLanguages=swe",
            "&includeItemTypes=Movie&hasSubtitles=true",
            "&includeItemTypes=Movie&hasSubtitles=false",
            "&includeItemTypes=Movie&isLocked=false",
            "&includeItemTypes=Movie&isPlaceHolder=false",
            "&includeItemTypes=Movie&minWidth=1&maxWidth=10000",
            "&includeItemTypes=Movie&minHeight=100000",
            "&includeItemTypes=Movie,Series&excludeLocationTypes=Virtual",
            "&includeItemTypes=Movie&isNews=false&isKids=false&isSports=false",
            "&includeItemTypes=Movie&isSeries=false",
            "&includeItemTypes=Movie&hasThemeSong=false",
            $"&includeItemTypes=Movie&excludeItemIds={movie}",
            "&includeItemTypes=Movie&imageTypes=Primary,Backdrop",
            "&includeItemTypes=Movie,Series&tags=tag1%7Ctag2",
            "&includeItemTypes=Movie&officialRatings=PG%7CR&years=2024,2025",
            "&includeItemTypes=MusicAlbum,Audio&isFavorite=false&filters=IsNotFolder",
            "&filters=IsFolder&includeItemTypes=Season",
            "&includeItemTypes=Movie&sortBy=Random&limit=0",
        };

        foreach (var query in queries)
        {
            await NoteQueryAsync(recorder, client, items + query);
        }

        await NoteQueryAsync(recorder, client, $"/Shows/{series}/Seasons?userId={user}&isSpecialSeason=true");
        await NoteQueryAsync(recorder, client, $"/Shows/{series}/Seasons?userId={user}&isSpecialSeason=false");
        await NoteQueryAsync(recorder, client, $"/Shows/{series}/Seasons?userId={user}&isMissing=false");
        await NoteQueryAsync(recorder, client, $"/Shows/{series}/Episodes?userId={user}&season=1&isMissing=false&startIndex=1&limit=1");

        recorder.Verify(Suite, "flow-filters");
    }

    [Fact]
    public async Task B_ParentalControls_MatchRecording()
    {
        await AcceptanceLibrary.GetAsync(_factory);
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);

        var created = JsonNode.Parse(await recorder.SendAsync(HttpMethod.Post, "/Users/New", JsonSerializer.Serialize(new { Name = "filtered", Password = "secret" })))!;
        var id = created["Id"]!.GetValue<string>();
        var items = $"/Items?userId={id}&recursive=true&includeItemTypes=Movie,Series,Episode,MusicAlbum,Audio";

        async Task Policy(string step, Action<JsonObject> change)
        {
            var policy = JsonNode.Parse(await client.GetStringAsync($"/Users/{id}", TestContext.Current.CancellationToken))!["Policy"]!.AsObject();
            policy["MaxParentalRating"] = null;
            policy["MaxParentalSubRating"] = null;
            policy["BlockUnratedItems"] = new JsonArray();
            policy["BlockedTags"] = new JsonArray();
            policy["AllowedTags"] = new JsonArray();
            change(policy);
            recorder.Note($"-- {step}");
            await recorder.SendAsync(HttpMethod.Post, $"/Users/{id}/Policy", policy.ToJsonString());
            await NoteQueryAsync(recorder, client, items);
        }

        await Policy("no restriction", _ => { });
        await Policy("at most PG", p => p["MaxParentalRating"] = 10);
        await Policy("at most PG, sub rating 0", p =>
        {
            p["MaxParentalRating"] = 10;
            p["MaxParentalSubRating"] = 0;
        });
        await Policy("unrated movies and series blocked", p => p["BlockUnratedItems"] = new JsonArray("Movie", "Series"));
        await Policy("unrated music blocked, at most R", p =>
        {
            p["BlockUnratedItems"] = new JsonArray("Music");
            p["MaxParentalRating"] = 17;
        });
        await Policy("tag1 blocked", p => p["BlockedTags"] = new JsonArray("tag1"));
        await Policy("only tag2 allowed", p => p["AllowedTags"] = new JsonArray("tag2"));
        await Policy("tag2 allowed and blocked", p =>
        {
            p["AllowedTags"] = new JsonArray("tag2");
            p["BlockedTags"] = new JsonArray("tag2");
        });

        await NoteQueryAsync(recorder, client, $"/Users/{id}/Views");
        await recorder.SendAsync(HttpMethod.Delete, $"/Users/{id}");
        recorder.Verify(Suite, "flow-parental-controls");
    }

    [Fact]
    public async Task C_FolderFilters_MatchRecording()
    {
        var library = await AcceptanceLibrary.GetAsync(_factory);
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var user = library.UserId.ToString("N");
        var movie = library.Movies[1].Id.ToString("N");

        async Task<string> FirstId(string url)
            => JsonNode.Parse(await client.GetStringAsync(url, TestContext.Current.CancellationToken))!["Items"]![0]!["Id"]!.GetValue<string>();

        // Queries on the children of a folder, without recursion, are filtered in memory.
        var parents = new[]
        {
            ("a season", await FirstId($"/Items?userId={user}&recursive=true&includeItemTypes=Season")),
            ("an album", library.Album.Id.ToString("N")),
            ("the movie library", JsonNode.Parse(await client.GetStringAsync($"/UserViews?userId={user}", TestContext.Current.CancellationToken))!["Items"]!.AsArray().First(v => v!["CollectionType"]?.GetValue<string>() == "movies")!["Id"]!.GetValue<string>()),
        };

        await client.PostAsync(new Uri($"/UserFavoriteItems/{movie}?userId={user}", UriKind.Relative), null, TestContext.Current.CancellationToken);
        await client.PostAsync(new Uri($"/UserItems/{library.Episodes[0].Id:N}/Rating?userId={user}&likes=true", UriKind.Relative), null, TestContext.Current.CancellationToken);

        var filters = new[]
        {
            string.Empty,
            "&filters=IsFavorite",
            "&filters=Likes",
            "&filters=Dislikes",
            "&filters=IsFavoriteOrLikes",
            "&filters=IsResumable",
            "&isFavorite=true",
            "&isLocked=false",
            "&hasOverview=true",
            "&hasImdbId=false",
            "&hasTmdbId=true",
            "&hasTvdbId=false",
            "&hasParentalRating=true",
            "&hasParentalRating=false",
            "&years=2024,2025",
            $"&ids={movie}",
            "&tags=tag1%7Ctag3",
            "&minCommunityRating=2",
            "&minCriticRating=1",
            "&minPremiereDate=2024-06-01T00:00:00Z",
            "&maxPremiereDate=2024-06-01T00:00:00Z",
            "&parentIndexNumber=1",
            "&indexNumber=2",
            "&isPlayed=false",
            "&isHd=false",
            "&hasSubtitles=false",
            "&hasTrailer=false",
            "&hasThemeSong=false",
            "&hasThemeVideo=false",
            "&hasSpecialFeature=false",
            "&imageTypes=Primary",
            "&genres=Comedy%7CDrama",
            "&officialRatings=PG",
            "&mediaTypes=Video",
            "&videoTypes=VideoFile",
            "&isMissing=false",
            "&isUnaired=false",
            "&nameStartsWith=M",
            "&nameLessThan=N",
            "&studios=Studio%20One",
            "&sortBy=SortName&sortOrder=Descending&startIndex=1&limit=2",
        };

        foreach (var (name, parent) in parents)
        {
            recorder.Note($"-- {name}");
            foreach (var filter in filters)
            {
                await NoteQueryAsync(recorder, client, $"/Items?userId={user}&parentId={parent}{filter}");
            }
        }

        recorder.Verify(Suite, "flow-folder-filters");
    }

    private static async Task NoteQueryAsync(HttpRecorder recorder, HttpClient client, string url)
    {
        using var response = await client.GetAsync(new Uri(url, UriKind.Relative), TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            recorder.Note($"{url} -> {(int)response.StatusCode}");
            return;
        }

        var node = JsonNode.Parse(body)!;
        var list = node as JsonArray ?? node["Items"] as JsonArray ?? [];
        var names = list.OfType<JsonObject>().Select(i => $"{i["Type"]}:{i["Name"]}").Order(StringComparer.Ordinal);
        recorder.Note($"{url} -> {node["TotalRecordCount"]?.ToString() ?? list.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)}: {string.Join(", ", names)}");
    }
}
