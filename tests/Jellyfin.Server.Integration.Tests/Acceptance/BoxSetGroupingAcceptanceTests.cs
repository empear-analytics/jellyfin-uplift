using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using MediaBrowser.Controller.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Movies and shows in a collection, grouped into it when whole libraries are listed recursively,
/// for each setting of the grouping options, and the filters and sort orders that turn the
/// grouping off; marking a show, a collection and a library played and unplayed; and the counts
/// of children the libraries and the collection give.
/// </summary>
public sealed class BoxSetGroupingAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "BoxSetGrouping";

    private readonly AcceptanceApplicationFactory _factory;

    public BoxSetGroupingAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task BoxSetGrouping_MatchesRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        OfflineLibraries.DisableRemoteFetchers(_factory);
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "boxsets-" + Path.GetFileName(_factory.Root));

        var movies = Path.Combine(root, "movies");
        foreach (var (name, year, extra) in new[]
        {
            ("Saga One", 2001, "<tag>saga</tag><studio>Saga Studio</studio><actor><name>Sam Saga</name></actor><mpaa>PG</mpaa><rating>8</rating>"),
            ("Saga Two", 2002, "<tag>saga</tag><studio>Saga Studio</studio><mpaa>PG</mpaa><rating>6</rating>"),
            ("Solo Film", 2003, "<genre>Drama</genre><plot>On its own.</plot><rating>7</rating>"),
        })
        {
            OfflineLibraries.Write(movies, $"{name} ({year})/{name} ({year}).mkv");
            OfflineLibraries.Write(movies, $"{name} ({year})/{name} ({year}).nfo", $"<movie><title>{name}</title><year>{year}</year>{extra}</movie>");
        }

        await OfflineLibraries.AddAsync(_factory, client, "Grouping Movies", "movies", movies);
        var shows = Path.Combine(root, "shows");
        OfflineLibraries.Write(shows, "Grouped Show/Season 1/Grouped Show S01E01.mkv");
        OfflineLibraries.Write(shows, "Grouped Show/Season 1/Grouped Show S01E02.mkv");
        OfflineLibraries.Write(shows, "Lone Show/Season 1/Lone Show S01E01.mkv");
        await OfflineLibraries.AddAsync(_factory, client, "Grouping Shows", "tvshows", shows);
        await _factory.ScanLibraryAsync();

        var libraries = JsonNode.Parse(await client.GetStringAsync("/Library/VirtualFolders", token))!.AsArray();
        string Library(string name) => libraries.First(l => l!["Name"]!.GetValue<string>() == name)!["ItemId"]!.GetValue<string>();
        async Task<string> IdAsync(string type, string name)
            => JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes={type}&searchTerm={Uri.EscapeDataString(name)}", token))!["Items"]![0]!["Id"]!.GetValue<string>();
        var sagaOne = await IdAsync("Movie", "Saga One");
        var sagaTwo = await IdAsync("Movie", "Saga Two");
        var groupedShow = await IdAsync("Series", "Grouped Show");
        var person = JsonNode.Parse(await client.GetStringAsync($"/Persons?userId={user}&searchTerm=Sam", token))!["Items"]![0]!["Id"]!.GetValue<string>();
        var studio = JsonNode.Parse(await client.GetStringAsync($"/Studios?userId={user}&searchTerm=Saga", token))!["Items"]![0]!["Id"]!.GetValue<string>();

        // A new collection's first save can race its items and drop them, so they are added again
        // until all three are in it.
        string saga;
        using (var response = await client.PostAsync(new Uri($"/Collections?name=Saga&ids={sagaOne},{sagaTwo},{groupedShow}", UriKind.Relative), null, token))
        {
            saga = JsonNode.Parse(await response.Content.ReadAsStringAsync(token))!["Id"]!.GetValue<string>();
        }

        for (var attempt = 0; attempt < 100; attempt++)
        {
            await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
            var count = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&parentId={saga}", token))!["TotalRecordCount"]!.GetValue<int>();
            if (count == 3)
            {
                break;
            }

            await Task.Delay(100, token);
            if (attempt % 10 == 9)
            {
                using (await client.PostAsync(new Uri($"/Collections/{saga}/Items?ids={sagaOne},{sagaTwo},{groupedShow}", UriKind.Relative), null, token))
                {
                }
            }
        }

        async Task ListAsync(string title, string query, string types = "Movie,Series,BoxSet")
        {
            var body = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes={types}&{query}", token))!;
            var names = body["Items"]!.AsArray().Select(i => $"{i!["Name"]}").Order(StringComparer.Ordinal);
            recorder.Note($"{title}: {string.Join(", ", names)}");
        }

        var configuration = _factory.Services.GetRequiredService<IServerConfigurationManager>().Configuration;
        try
        {
            foreach (var (groupMovies, groupShows) in new[] { (false, false), (true, false), (false, true), (true, true) })
            {
                configuration.EnableGroupingMoviesIntoCollections = groupMovies;
                configuration.EnableGroupingShowsIntoCollections = groupShows;
                recorder.Note($"-- movies grouped {groupMovies}, shows grouped {groupShows}");
                await ListAsync("movies", $"parentId={Library("Grouping Movies")}");
                await ListAsync("shows", $"parentId={Library("Grouping Shows")}");
                await ListAsync("movies asking to collapse", $"parentId={Library("Grouping Movies")}&collapseBoxSetItems=true");
                await ListAsync("only movies", $"parentId={Library("Grouping Movies")}", "Movie");
            }

            recorder.Note("-- filters and sort orders, with both grouped");
            var filters = new[]
            {
                "isFavorite=false", "filters=IsFavoriteOrLikes", "filters=Likes", "isPlayed=false", "filters=IsResumable", "filters=IsNotFolder",
                "hasImdbId=false", "hasOfficialRating=true", "hasOverview=false", "hasParentalRating=true", "hasSpecialFeature=false", "hasSubtitles=false",
                "hasThemeSong=false", "hasThemeVideo=false", "hasTmdbId=false", "hasTrailer=false", "imageTypes=Primary", "is3D=false", "is4K=false",
                "isHd=false", "isLocked=false", "isPlaceHolder=false", $"personIds={person}", "person=Sam%20Saga", $"ids={sagaOne},{sagaTwo}", $"studioIds={studio}",
                "videoTypes=VideoFile", "years=2001,2002", "tags=saga", "officialRatings=PG", "minIndexNumber=1", "genres=Drama", "sortBy=CommunityRating",
                "sortBy=CriticRating", "sortBy=Runtime", "sortBy=SortName",
            };
            foreach (var filter in filters)
            {
                await ListAsync(filter, $"parentId={Library("Grouping Movies")}&{filter}");
            }
        }
        finally
        {
            configuration.EnableGroupingMoviesIntoCollections = false;
            configuration.EnableGroupingShowsIntoCollections = false;
        }

        recorder.Note("-- counts of children");
        var counted = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&ids={Library("Grouping Movies")},{Library("Grouping Shows")},{saga},{groupedShow}&fields=ChildCount,RecursiveItemCount", token))!["Items"]!.AsArray();
        foreach (var item in counted.OrderBy(i => i!["Name"]!.GetValue<string>(), StringComparer.Ordinal))
        {
            recorder.Note($"{item!["Name"]}: children {item["ChildCount"]?.ToString() ?? "-"}, items {item["RecursiveItemCount"]?.ToString() ?? "-"}");
        }

        recorder.Note("-- marking played and unplayed");
        async Task NotePlayedAsync(string title)
        {
            var items = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie,Episode&sortBy=SortName", token))!["Items"]!.AsArray();
            var played = items.Where(i => i!["UserData"]!["Played"]!.GetValue<bool>()).Select(i => i!["Name"]!.GetValue<string>());
            var folders = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&ids={saga},{groupedShow},{Library("Grouping Movies")}", token))!["Items"]!.AsArray()
                .OrderBy(i => i!["Name"]!.GetValue<string>(), StringComparer.Ordinal)
                .Select(i => $"{i!["Name"]} {(i["UserData"]!["Played"]!.GetValue<bool>() ? "played" : "unplayed")} ({i["UserData"]!["UnplayedItemCount"]?.ToString() ?? "-"} left)");
            recorder.Note($"{title}: played {string.Join(", ", played)}; {string.Join(", ", folders)}");
        }

        async Task MarkAsync(HttpMethod method, string id, string title)
        {
            using var request = new HttpRequestMessage(method, new Uri($"/UserPlayedItems/{id}?userId={user}", UriKind.Relative));
            using var response = await client.SendAsync(request, token);
            recorder.Note($"{title}: {(int)response.StatusCode}");
            await NotePlayedAsync("  then");
        }

        await NotePlayedAsync("at first");
        await MarkAsync(HttpMethod.Post, groupedShow, "Grouped Show marked played");
        await MarkAsync(HttpMethod.Delete, groupedShow, "Grouped Show marked unplayed");
        await MarkAsync(HttpMethod.Post, saga, "the Saga collection marked played");
        await MarkAsync(HttpMethod.Delete, saga, "the Saga collection marked unplayed");
        await MarkAsync(HttpMethod.Post, Library("Grouping Movies"), "the movie library marked played");
        await MarkAsync(HttpMethod.Delete, Library("Grouping Movies"), "the movie library marked unplayed");

        recorder.Verify(Suite, "flow-box-set-grouping");
    }
}
