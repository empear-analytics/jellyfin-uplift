using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Search hints for one word over movies and music of the suite's own: the order of an exact
/// match, a match at the start of the name, at the start of a later word and anywhere in a word;
/// a movie found by its original title only and one found by its sort title only; paging; the
/// item types asked for or left out where items of other types match better; the genres, people,
/// studios and artists asked for with and without media; artists within one library; a search
/// within one library; and terms made only of punctuation. Recorded: the hints by kind of match,
/// whether the better matches came first, and their total.
/// </summary>
public sealed class SearchHintsAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "SearchHints";

    private const string Probe = """
        {
          "streams": [ { "index": 0, "codec_name": "flac", "codec_type": "audio", "sample_rate": "44100", "channels": 2 } ],
          "format": { "format_name": "flac", "duration": "10.0" }
        }
        """;

    private readonly AcceptanceApplicationFactory _factory;

    public SearchHintsAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task SearchHints_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "hints-" + Path.GetFileName(_factory.Root));
        ProbedMediaAcceptanceTests.UseStandInProbe(_factory, root);

        void Movie(string folder, string extra = "")
        {
            var title = folder[..folder.IndexOf(" (", StringComparison.Ordinal)];
            OfflineLibraries.Write(root, $"movies/{folder}/{folder}.mkv", "not real media");
            OfflineLibraries.Write(root, $"movies/{folder}/movie.nfo", $"<movie><title>{title}</title><year>{folder[^5..^1]}</year>{extra}</movie>");
        }

        Movie("Zephyrus Rising (2002)", "<genre>Genre Zephyr</genre><studio>Studio Zephyr</studio><actor><name>Actor Zephyr</name><role>Self</role></actor>");
        Movie("The Zephyr Road (2003)");
        Movie("Blue Zephyrs (2004)");
        Movie("Kaze (2005)", "<originaltitle>Le ZEPHYR Ancien</originaltitle>");
        Movie("Alpha (2006)", "<sorttitle>Zephyr Sorted</sorttitle>");
        Movie("Dot.Com (2007)");
        Movie("C+ Minus (2008)");

        void Track(string file, string title)
        {
            OfflineLibraries.Write(root, $"music/Band Zephyr/Album Zephyr/{file}", TaggedAudioAcceptanceTests.Flac([("TITLE", title), ("ARTIST", "Band Zephyr"), ("ALBUMARTIST", "Band Zephyr"), ("ALBUM", "Album Zephyr"), ("GENRE", "Wave Zephyr")]));
            OfflineLibraries.Write(root, $"music/Band Zephyr/Album Zephyr/{file}.probe.json", Probe);
        }

        Track("01 - one.flac", "Zephyr");
        Track("02 - two.flac", "Zephyr");
        Track("03 - three.flac", "Zephyr");

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Hint Movies", "movies", Path.Combine(root, "movies"));
        await OfflineLibraries.AddAsync(_factory, client, "Hint Music", "music", Path.Combine(root, "music"));
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var folders = JsonNode.Parse(await client.GetStringAsync("/Library/VirtualFolders", token))!.AsArray();
        string LibraryId(string name) => folders.First(f => f!["Name"]!.GetValue<string>() == name)!["ItemId"]!.GetValue<string>();
        var movies = LibraryId("Hint Movies");
        var music = LibraryId("Hint Music");

        // Hints that match alike are ordered by their random ids, so within one kind of match the
        // hints are noted by name, after checking that the kinds come in order.
        async Task HintsAsync(string title, string query)
        {
            var body = JsonNode.Parse(await client.GetStringAsync("/Search/Hints?" + query, token))!;
            var term = System.Web.HttpUtility.ParseQueryString(query)["searchTerm"]!.ToLowerInvariant();
            var hints = body["SearchHints"]!.AsArray().Select(h => (Type: h!["Type"]!.GetValue<string>(), Name: h["Name"]!.GetValue<string>())).ToList();
            var tiers = hints.Select(h => Tier(h.Name.ToLowerInvariant(), term)).ToList();
            var inOrder = tiers.Zip(tiers.Skip(1)).All(p => p.First <= p.Second);
            var listed = hints.Zip(tiers).OrderBy(h => h.Second).ThenBy(h => h.First.Name, StringComparer.Ordinal).ThenBy(h => h.First.Type, StringComparer.Ordinal)
                .GroupBy(h => h.Second)
                .Select(g => $"{TierName(g.Key)} [{string.Join(", ", g.Select(h => $"{h.First.Type} {h.First.Name}"))}]");
            recorder.Note($"{title}: total {body["TotalRecordCount"]}, {(inOrder ? "best match first" : "NOT best match first")}: {string.Join(" ", listed)}");
        }

        recorder.Note("-- ranking and matching");
        await HintsAsync("zephyr", "searchTerm=zephyr");
        await HintsAsync("zephyr, from the third, three of them", "searchTerm=zephyr&startIndex=2&limit=3");
        await HintsAsync("ancien (an original title)", "searchTerm=ancien");
        await HintsAsync("sorted (a sort title)", "searchTerm=sorted");
        await HintsAsync("dot", "searchTerm=dot");
        await HintsAsync("a full stop", "searchTerm=.");
        await HintsAsync("a plus", "searchTerm=%2B");

        recorder.Note("-- item types, where tracks match better than movies");
        await HintsAsync("movies, two of them", "searchTerm=zephyr&includeItemTypes=Movie&limit=2");
        await HintsAsync("movies, one of them", "searchTerm=zephyr&includeItemTypes=Movie&limit=1");
        await HintsAsync("all but tracks, one of them", "searchTerm=zephyr&excludeItemTypes=Audio&limit=1");
        await HintsAsync("all but tracks and movies", "searchTerm=zephyr&excludeItemTypes=Audio,Movie");

        recorder.Note("-- genres, people, studios and artists");
        await HintsAsync("no media", "searchTerm=zephyr&includeMedia=false");
        await HintsAsync("no media, people or genres", "searchTerm=zephyr&includeMedia=false&includePeople=false&includeGenres=false");
        await HintsAsync("no media, no studios or artists", "searchTerm=zephyr&includeMedia=false&includeStudios=false&includeArtists=false");
        await HintsAsync("no media, people asked for", "searchTerm=zephyr&includeMedia=false&includeItemTypes=Person");
        await HintsAsync("no media, genres asked for", "searchTerm=zephyr&includeMedia=false&includeItemTypes=Genre");
        await HintsAsync("no media, studios and artists asked for", "searchTerm=zephyr&includeMedia=false&includeItemTypes=Studio,MusicArtist");
        await HintsAsync("media, no people, genres, studios or artists", "searchTerm=zephyr&includePeople=false&includeGenres=false&includeStudios=false&includeArtists=false");

        recorder.Note("-- within one library");
        await HintsAsync("artists", "searchTerm=zephyr&includeItemTypes=MusicArtist");
        await HintsAsync("artists in the music library", $"searchTerm=zephyr&includeItemTypes=MusicArtist&parentId={music}");
        await HintsAsync("artists in the movie library", $"searchTerm=zephyr&includeItemTypes=MusicArtist&parentId={movies}");
        await HintsAsync("all in the movie library", $"searchTerm=zephyr&parentId={movies}");

        recorder.Verify(Suite, "flow-search-hints");
    }

    private static int Tier(string name, string term)
        => name == term ? 0 : name.StartsWith(term, StringComparison.Ordinal) ? 1 : name.Contains(term + " ", StringComparison.Ordinal) ? 2 : 3;

    private static string TierName(int tier) => tier switch
    {
        0 => "exact",
        1 => "start",
        2 => "word start",
        _ => "elsewhere"
    };
}
