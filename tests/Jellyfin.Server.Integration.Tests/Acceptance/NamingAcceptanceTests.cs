using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Acceptance tests for how folder and file names are understood: season folders named in many
/// ways (in a shows library and in a mixed one), specials placed between episodes by their
/// NFO's airs-before and airs-after numbers, and audiobooks split in chapters and parts or kept
/// in several versions.
/// </summary>
/// <remarks>
/// A class of its own, with libraries of its own that fetch nothing. Set
/// JELLYFIN_ACCEPTANCE_RECORD=1 to (re)record.
/// </remarks>
[TestCaseOrderer(typeof(OrdinalTestCaseOrderer))]
public sealed class NamingAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "Naming";

    private static readonly string[] _seasonFolders =
    [
        "1",
        "02",
        "Season 3 (2010)",
        "Season 4 [Remastered]",
        "S05",
        "Staffel 6",
        "Saison 7",
        "Season 2020",
        "Show A 08",
        "Season 09 Part 2",
        "Series 10",
        "Specials",
        "Extras",
        "Disc 1",
        "2 (1999) 3",
    ];

    private static readonly string[] _audioBooks =
    [
        "Author/Single Book/Single Book.mp3",
        "Author/Versions Book (2001)/Versions Book (2001).mp3",
        "Author/Versions Book (2001)/Versions Book (2001).m4b",
        "Author/Versions Book (2001)/Versions.Book.flac",
        "Author/Chapter Book/Chapter 1.mp3",
        "Author/Chapter Book/Chapter 2.mp3",
        "Author/Chapter Book/ch03.mp3",
        "Author/Chapter Book/Bonus Interview.mp3",
        "Author/Chapter Book/audiobook.mp3",
        "Author/Part Book/Part Book Part 1.mp3",
        "Author/Part Book/Part Book Part 2.mp3",
        "Author/Part Book/Part Book pt3.mp3",
        "Author/Mixed Book/01 Opening.mp3",
        "Author/Mixed Book/02 Middle.mp3",
        "Author/Mixed Book/Notes.mp3",
        "Author/Mixed Book/Other Notes.mp3",
    ];

    private readonly AcceptanceApplicationFactory _factory;

    public NamingAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Naming_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var stamp = Path.GetFileName(_factory.Root);
        var shows = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "naming-shows-" + stamp);
        var mixed = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "naming-mixed-" + stamp);
        var books = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "naming-books-" + stamp);

        foreach (var folder in _seasonFolders)
        {
            OfflineLibraries.Write(shows, $"Show A/{folder}/Show A - Episode.mkv", "x");
        }

        // Episodes and specials whose NFOs place the specials in the aired order.
        foreach (var (file, nfo) in new[]
        {
            ("Show B/Season 1/Show B S01E01.mkv", "<episodedetails><title>One One</title><season>1</season><episode>1</episode></episodedetails>"),
            ("Show B/Season 1/Show B S01E02.mkv", "<episodedetails><title>One Two</title><season>1</season><episode>2</episode></episodedetails>"),
            ("Show B/Season 2/Show B S02E01.mkv", "<episodedetails><title>Two One</title><season>2</season><episode>1</episode></episodedetails>"),
            ("Show B/Season 2/Show B S02E02.mkv", "<episodedetails><title>Two Two</title><season>2</season><episode>2</episode></episodedetails>"),
            ("Show B/Specials/Show B S00E01.mkv", "<episodedetails><title>Before Two Two</title><season>0</season><episode>1</episode><airsbefore_season>2</airsbefore_season><airsbefore_episode>2</airsbefore_episode></episodedetails>"),
            ("Show B/Specials/Show B S00E02.mkv", "<episodedetails><title>After One</title><season>0</season><episode>2</episode><airsafter_season>1</airsafter_season></episodedetails>"),
            ("Show B/Specials/Show B S00E03.mkv", "<episodedetails><title>Before Season Two</title><season>0</season><episode>3</episode><airsbefore_season>2</airsbefore_season></episodedetails>"),
            ("Show B/Specials/Show B S00E04.mkv", "<episodedetails><title>Unplaced</title><season>0</season><episode>4</episode></episodedetails>"),
            ("Show B/Specials/Show B S00E05.mkv", "<episodedetails><title>Before One One</title><season>0</season><episode>5</episode><airsbefore_season>1</airsbefore_season><airsbefore_episode>1</airsbefore_episode></episodedetails>"),
        })
        {
            OfflineLibraries.Write(shows, file, "x");
            OfflineLibraries.Write(shows, Path.ChangeExtension(file, ".nfo"), nfo);
        }

        foreach (var folder in new[] { "Season 1", "Season 2 (2002)", "3", "Bonus" })
        {
            OfflineLibraries.Write(mixed, $"Mixed Show/{folder}/Mixed Show S01E01.mkv", "x");
        }

        foreach (var file in _audioBooks)
        {
            OfflineLibraries.Write(books, file, "not real audio");
        }

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Naming Shows", "tvshows", shows);
        await OfflineLibraries.AddAsync(_factory, client, "Naming Mixed", null, mixed);
        await OfflineLibraries.AddAsync(_factory, client, "Naming Books", "books", books);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        string Rel(JsonNode? item)
        {
            var path = item?["Path"]?.GetValue<string>() ?? string.Empty;
            foreach (var root in new[] { shows, mixed, books })
            {
                if (path.StartsWith(root, StringComparison.Ordinal))
                {
                    return path.Length == root.Length ? "." : path[(root.Length + 1)..].Replace('\\', '/');
                }
            }

            return path.Length == 0 ? "-" : "?";
        }

        async Task NoteAsync(string title, string query, bool keepOrder = false)
        {
            var items = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&fields=Path,ParentId&enableImages=false{query}", token))!["Items"]!.AsArray();
            var lines = items.Select(i => $"  {i!["Type"]} | {i["Name"]} | season {i["ParentIndexNumber"]?.ToString() ?? "-"} | index {i["IndexNumber"]?.ToString() ?? "-"} | {Rel(i)}");
            recorder.Note($"{title}: {items.Count}");
            foreach (var line in keepOrder ? lines : lines.Order(StringComparer.Ordinal))
            {
                recorder.Note(line);
            }
        }

        async Task<string> IdAsync(string name, string type)
            => JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes={type}&searchTerm={Uri.EscapeDataString(name)}", token))!["Items"]!.AsArray().First(i => i!["Name"]!.GetValue<string>() == name)!["Id"]!.GetValue<string>();

        var showA = await IdAsync("Show A", "Series");
        var showB = await IdAsync("Show B", "Series");
        var mixedShow = await IdAsync("Mixed Show", "Series");
        await NoteAsync("Show A seasons", $"&parentId={showA}&includeItemTypes=Season");
        await NoteAsync("Show A episodes", $"&parentId={showA}&includeItemTypes=Episode");
        await NoteAsync("Show B in aired order", $"&parentId={showB}&includeItemTypes=Episode&sortBy=AiredEpisodeOrder", keepOrder: true);
        await NoteAsync("Show B in aired order, descending", $"&parentId={showB}&includeItemTypes=Episode&sortBy=AiredEpisodeOrder&sortOrder=Descending", keepOrder: true);
        await NoteAsync("Mixed Show seasons", $"&parentId={mixedShow}&includeItemTypes=Season");
        await NoteAsync("Mixed library", $"&parentId={JsonNode.Parse(await client.GetStringAsync($"/UserViews?userId={user}", token))!["Items"]!.AsArray().First(v => v!["Name"]!.GetValue<string>() == "Naming Mixed")!["Id"]}");
        await NoteAsync("Audiobooks", "&includeItemTypes=AudioBook");

        // The episodes endpoint orders in memory, and can show specials within their seasons.
        async Task NoteEpisodesAsync(string title, string query)
        {
            var items = JsonNode.Parse(await client.GetStringAsync($"/Shows/{showB}/Episodes?userId={user}&fields=Path{query}", token))!["Items"]!.AsArray();
            recorder.Note($"{title}: {items.Count}");
            foreach (var item in items)
            {
                recorder.Note($"  {item!["Name"]} | season {item["ParentIndexNumber"]?.ToString() ?? "-"} | index {item["IndexNumber"]?.ToString() ?? "-"}");
            }
        }

        await NoteEpisodesAsync("Show B episodes", string.Empty);
        await NoteEpisodesAsync("Show B episodes in aired order", "&sortBy=AiredEpisodeOrder");
        var seasonTwo = JsonNode.Parse(await client.GetStringAsync($"/Shows/{showB}/Seasons?userId={user}", token))!["Items"]!.AsArray().First(i => i!["IndexNumber"]?.GetValue<int>() == 2)!["Id"]!.GetValue<string>();
        await NoteEpisodesAsync("Show B season 2", $"&seasonId={seasonTwo}");
        await NoteEpisodesAsync("Show B season 2 by number", "&season=2");
        await NoteEpisodesAsync("Show B from Two One", $"&startItemId={await IdAsync("Two One", "Episode")}");

        var configuration = JsonNode.Parse(await client.GetStringAsync("/System/Configuration", token))!.AsObject();
        configuration["DisplaySpecialsWithinSeasons"] = true;
        using (var saved = await client.PostAsync(new Uri("/System/Configuration", UriKind.Relative), new StringContent(configuration.ToJsonString(), System.Text.Encoding.UTF8, "application/json"), token))
        {
            recorder.Note($"specials shown within seasons: {(int)saved.StatusCode}");
        }

        await NoteEpisodesAsync("Show B season 2, specials within", $"&seasonId={seasonTwo}");
        await NoteEpisodesAsync("Show B season 2, specials within, aired order", $"&seasonId={seasonTwo}&sortBy=AiredEpisodeOrder");
        await NoteAsync("Show B season 2 children, specials within", $"&parentId={seasonTwo}&recursive=false", keepOrder: true);

        recorder.Verify(Suite, "flow-naming");
    }
}
