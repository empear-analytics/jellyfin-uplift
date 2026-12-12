using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Acceptance tests for files that belong to a media file: external subtitles, audio tracks and
/// lyrics, whose names carry language, title and flags; and .strm shortcuts.
/// </summary>
/// <remarks>
/// A class of its own, with libraries of its own. The media files are not real (the server
/// cannot probe them), so the external streams stay empty: what is recorded is the items, their
/// sources (a shortcut's URL becomes an HTTP source) and that adding files beside them changes
/// nothing until media can be probed. Set JELLYFIN_ACCEPTANCE_RECORD=1 to
/// (re)record.
/// </remarks>
[TestCaseOrderer(typeof(OrdinalTestCaseOrderer))]
public sealed class ExternalFileAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "ExternalFiles";

    private static readonly string[] _movieFiles =
    [
        "Film (2020)/Film (2020).mkv",
        "Film (2020)/Film (2020).srt",
        "Film (2020)/Film (2020).en.srt",
        "Film (2020)/Film (2020).eng.forced.srt",
        "Film (2020)/Film (2020).de.default.ass",
        "Film (2020)/Film (2020).French.Forced.ssa",
        "Film (2020)/Film (2020).en.sdh.srt",
        "Film (2020)/Film (2020).hi.srt",
        "Film (2020)/Film (2020).en.hi.srt",
        "Film (2020)/Film (2020).Director Commentary.en.vtt",
        "Film (2020)/Film (2020).pt-BR.srt",
        "Film (2020)/Film (2020).zz.srt",
        "Film (2020)/Film (2020).sub",
        "Film (2020)/Film (2020).idx",
        "Film (2020)/Film (2020).en.mka",
        "Film (2020)/Film (2020).Commentary.ac3",
        "Film (2020)/Film (2020).ja.default.forced.dts",
        "Film (2020)/Film (2020).txt",
        "Film (2020)/Other Film.en.srt",
        "Film (2020)/Subs/Film (2020).es.srt",
        "Film (2020)/Subs/English.srt",
        "Shortcut (2021)/Shortcut (2021).strm",
        "Blank Shortcut (2022)/Blank Shortcut (2022).strm",
    ];

    private static readonly string[] _musicFiles =
    [
        "Band/Record/01 - Song.mp3",
        "Band/Record/01 - Song.lrc",
        "Band/Record/02 - Other.mp3",
        "Band/Record/02 - Other.en.txt",
        "Band/Record/03 - Third.flac",
        "Band/Record/03 - Third.elrc",
    ];

    private readonly AcceptanceApplicationFactory _factory;

    public ExternalFileAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ExternalFiles_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client) { MaskEtags = true };
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", TestContext.Current.CancellationToken))!["Id"]!.GetValue<string>();
        var stamp = Path.GetFileName(_factory.Root);
        var movies = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "external-movies-" + stamp);
        var music = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "external-music-" + stamp);
        foreach (var file in _movieFiles)
        {
            OfflineLibraries.Write(movies, file, file.EndsWith(".strm", System.StringComparison.Ordinal) ? Strm(file) : "not real media");
        }

        foreach (var file in _musicFiles)
        {
            OfflineLibraries.Write(music, file, file.EndsWith(".mp3", System.StringComparison.Ordinal) || file.EndsWith(".flac", System.StringComparison.Ordinal) ? "not real audio" : "[00:01.00]A line");
        }

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "External Movies", "movies", movies);
        await OfflineLibraries.AddAsync(_factory, client, "External Music", "music", music);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        const string Fields = "fields=Path,MediaStreams,MediaSources&enableImages=false";
        async Task RecordAsync()
        {
            await recorder.SendAsync(HttpMethod.Get, $"/Items?userId={user}&recursive=true&includeItemTypes=Movie&sortBy=SortName&{Fields}");
            await recorder.SendAsync(HttpMethod.Get, $"/Items?userId={user}&recursive=true&includeItemTypes=Audio&sortBy=SortName&{Fields}");
        }

        await RecordAsync();

        // A subtitle and a lyric file added, and one removed; the next scan notices them.
        OfflineLibraries.Write(movies, "Film (2020)/Film (2020).it.forced.srt", "1");
        OfflineLibraries.Write(music, "Band/Record/02 - Other.lrc", "[00:02.00]Another line");
        File.Delete(Path.Combine(movies, "Film (2020)/Film (2020).en.srt"));
        File.SetLastWriteTimeUtc(Path.Combine(movies, "Film (2020)/Film (2020).hi.srt"), System.DateTime.UtcNow.AddMinutes(1));
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
        var film = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie&searchTerm=Film", TestContext.Current.CancellationToken))!["Items"]!.AsArray().First()!["Id"]!.GetValue<string>();
        recorder.Note("-- after adding and removing files");
        await RecordAsync();

        await recorder.SendAsync(HttpMethod.Get, $"/Items/{film}/PlaybackInfo?userId={user}");

        recorder.Verify(Suite, "flow-external-files");
    }

    private static string Strm(string file)
        => file.StartsWith("Blank", System.StringComparison.Ordinal)
            ? "\n\n"
            : "  http://upstream.acceptance.test/files/stream.mkv  \n# a comment\n";
}
