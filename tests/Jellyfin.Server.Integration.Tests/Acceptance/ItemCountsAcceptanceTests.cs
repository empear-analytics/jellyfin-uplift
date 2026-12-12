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
/// The counts the server gives for people, genres and years (how many movies, series and
/// episodes each has), and for a show split across the two folders of a library that groups
/// series automatically: its seasons and episodes counted once each, played and unplayed.
/// </summary>
public sealed class ItemCountsAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "ItemCounts";

    private readonly AcceptanceApplicationFactory _factory;

    public ItemCountsAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ItemCounts_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        OfflineLibraries.DisableRemoteFetchers(_factory);
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "itemcounts-" + Path.GetFileName(_factory.Root));

        // Movies: Ann acts in two and directs one of them, Bob acts in the third.
        var movies = Path.Combine(root, "movies");
        void Movie(string name, int year, string genre, string people)
        {
            OfflineLibraries.Write(movies, $"{name} ({year})/{name} ({year}).mkv");
            OfflineLibraries.Write(movies, $"{name} ({year})/{name} ({year}).nfo", $"<movie><title>{name}</title><year>{year}</year><genre>{genre}</genre>{people}</movie>");
        }

        Movie("Count One", 2001, "Drama", "<actor><name>Ann Count</name><role>Lead</role></actor><director>Ann Count</director>");
        Movie("Count Two", 2001, "Drama", "<actor><name>Ann Count</name><role>Friend</role></actor>");
        Movie("Count Three", 2002, "Comedy", "<actor><name>Bob Count</name><role>Lead</role></actor>");
        await OfflineLibraries.AddAsync(_factory, client, "Count Movies", "movies", movies);

        // A show split across the two folders of a library, the second episode in both.
        var showsA = Path.Combine(root, "shows-a");
        var showsB = Path.Combine(root, "shows-b");
        foreach (var (folder, episodes) in new[] { (showsA, new[] { 1, 2 }), (showsB, new[] { 2, 3 }) })
        {
            OfflineLibraries.Write(folder, "Twin Show/tvshow.nfo", "<tvshow><title>Twin Show</title><year>2010</year><genre>Drama</genre><actor><name>Ann Count</name><role>Host</role></actor></tvshow>");
            foreach (var episode in episodes)
            {
                OfflineLibraries.Write(folder, $"Twin Show/Season 1/Twin Show S01E0{episode}.mkv");
            }
        }

        var options = new JsonObject
        {
            ["LibraryOptions"] = new JsonObject
            {
                ["EnableAutomaticSeriesGrouping"] = true,
                ["EnableRealtimeMonitor"] = false,
                ["EnableChapterImageExtraction"] = false,
                ["EnableTrickplayImageExtraction"] = false,
                ["MetadataSavers"] = new JsonArray(),
                ["LocalMetadataReaderOrder"] = new JsonArray("Nfo"),
            }
        };
        using (var response = await client.PostAsync(
            new Uri($"/Library/VirtualFolders?name=Count%20Shows&collectionType=tvshows&paths={Uri.EscapeDataString(showsA)}&paths={Uri.EscapeDataString(showsB)}", UriKind.Relative),
            new StringContent(options.ToJsonString(), Encoding.UTF8, "application/json"),
            token))
        {
            recorder.Note($"shows library in two folders, grouping series: {(int)response.StatusCode}");
        }

        await _factory.ScanLibraryAsync();

        static string Count(JsonNode node, string field) => node[field]?.ToString() ?? "-";

        async Task NoteNamesAsync(string title, string url)
        {
            var items = JsonNode.Parse(await client.GetStringAsync(url, token))!["Items"]!.AsArray();
            recorder.Note($"-- {title}");
            foreach (var item in items.OrderBy(i => i!["Name"]!.GetValue<string>(), StringComparer.Ordinal))
            {
                recorder.Note($"{item!["Name"]}: movies {Count(item, "MovieCount")}, series {Count(item, "SeriesCount")}, episodes {Count(item, "EpisodeCount")}");
            }
        }

        await NoteNamesAsync("people", $"/Persons?userId={user}&fields=ItemCounts");
        await NoteNamesAsync("genres", $"/Genres?userId={user}&fields=ItemCounts");
        await NoteNamesAsync("years", $"/Years?userId={user}&recursive=true&fields=ItemCounts");

        // The person and year listings leave the counts out (a finding); asked for by id, they come.
        async Task<string> IdsAsync(string url)
            => string.Join(',', JsonNode.Parse(await client.GetStringAsync(url, token))!["Items"]!.AsArray().Select(i => i!["Id"]!.GetValue<string>()));
        await NoteNamesAsync("people by id", $"/Items?userId={user}&ids={await IdsAsync($"/Persons?userId={user}")}&fields=ItemCounts");
        await NoteNamesAsync("years by id", $"/Items?userId={user}&ids={await IdsAsync($"/Years?userId={user}&recursive=true")}&fields=ItemCounts");
        await NoteNamesAsync("genres by id", $"/Items?userId={user}&ids={await IdsAsync($"/Genres?userId={user}")}&fields=ItemCounts");

        async Task NoteShowsAsync(string title)
        {
            recorder.Note($"-- {title}");
            var shows = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Series&fields=ChildCount,RecursiveItemCount", token))!["Items"]!.AsArray();
            foreach (var show in shows)
            {
                var data = show!["UserData"]!;
                recorder.Note($"{show["Name"]}: children {Count(show, "ChildCount")}, items {Count(show, "RecursiveItemCount")}, unplayed {Count(data, "UnplayedItemCount")}, played {data["Played"]}");
                var seasons = JsonNode.Parse(await client.GetStringAsync($"/Shows/{show["Id"]}/Seasons?userId={user}&fields=ChildCount", token))!["Items"]!.AsArray();
                foreach (var season in seasons)
                {
                    recorder.Note($"  {season!["Name"]}: children {Count(season, "ChildCount")}, unplayed {Count(season["UserData"]!, "UnplayedItemCount")}");
                }

                var episodes = JsonNode.Parse(await client.GetStringAsync($"/Shows/{show["Id"]}/Episodes?userId={user}", token))!["Items"]!.AsArray();
                recorder.Note("  episodes: " + string.Join(", ", episodes.Select(e => e!["Name"]!.GetValue<string>()).Order(StringComparer.Ordinal)));
            }
        }

        await NoteShowsAsync("shows");

        var first = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Episode&sortBy=SortName&limit=1", token))!["Items"]![0]!;
        using (await client.PostAsync(new Uri($"/UserPlayedItems/{first["Id"]}?userId={user}", UriKind.Relative), null, token))
        {
        }

        await NoteShowsAsync($"shows after {first["Name"]} is played");

        recorder.Verify(Suite, "flow-item-counts");
    }
}
