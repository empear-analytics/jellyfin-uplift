using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// When a default refresh probes a media file again: after the file was modified (also an ISO
/// image), when an external subtitle, audio track or lyric file appeared, and when the item has
/// no run time or bitrate yet; and not when nothing changed. Also which addresses in .strm files
/// the server keeps as the item's remote path.
/// </summary>
/// <remarks>
/// The stand-in for ffprobe of <see cref="ProbedMediaAcceptanceTests"/> answers with the
/// .probe.json beside each file; the answers change before the refresh, so a new run time shows
/// a new probe. The .strm addresses point at this machine and are never fetched.
/// </remarks>
public sealed class ProbeChangesAcceptanceTests : IClassFixture<ProbeChangesAcceptanceTests.ProbeChangesFactory>
{
    private const string Suite = "ProbeChanges";

    private static readonly string[] _strm =
    [
        "http://127.0.0.1:9/http.ts",
        "HTTPS://127.0.0.1:9/https.ts",
        "rtsp://127.0.0.1:9/rtsp",
        "rtp://127.0.0.1:9",
        "ftp://127.0.0.1:9/ftp.ts",
        "file:///tmp/local.ts",
        "/tmp/plain-path.ts",
    ];

    private readonly ProbeChangesFactory _factory;

    public ProbeChangesAcceptanceTests(ProbeChangesFactory factory)
    {
        _factory = factory;
    }

    private static string VideoProbe(double? seconds)
        => $$"""
        {
          "streams": [ { "index": 0, "codec_name": "h264", "codec_type": "video", "width": 1280, "height": 720 }, { "index": 1, "codec_name": "aac", "codec_type": "audio", "channels": 2 } ],
          "format": { "format_name": "matroska"{{(seconds is null ? string.Empty : $", \"duration\": \"{seconds.Value.ToString("0.0", CultureInfo.InvariantCulture)}\", \"bit_rate\": \"1000000\"")}} }
        }
        """;

    private static string AudioProbe(double? seconds)
        => $$"""
        {
          "streams": [ { "index": 0, "codec_name": "flac", "codec_type": "audio", "channels": 2, "sample_rate": "44100" } ],
          "format": { "format_name": "flac"{{(seconds is null ? string.Empty : $", \"duration\": \"{seconds.Value.ToString("0.0", CultureInfo.InvariantCulture)}\", \"bit_rate\": \"900000\"")}} }
        }
        """;

    [Fact]
    public async Task ProbeChanges_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "probechanges-" + Path.GetFileName(_factory.Root));
        ProbedMediaAcceptanceTests.UseStandInProbe(_factory, root);

        (string File, bool Audio, double? First)[] media =
        [
            ("movies/Unchanged (2001)/Unchanged (2001).mkv", false, 60),
            ("movies/Modified (2002)/Modified (2002).mkv", false, 60),
            ("movies/Subtitled (2003)/Subtitled (2003).mkv", false, 60),
            ("movies/Dubbed (2004)/Dubbed (2004).mkv", false, 60),
            ("movies/Unmeasured (2005)/Unmeasured (2005).mkv", false, null),
            ("movies/Image (2006)/Image (2006).iso", false, 60),
            ("music/Artist/Album/01 - unchanged.flac", true, 10),
            ("music/Artist/Album/02 - lyrics.flac", true, 10),
            ("music/Artist/Album/03 - unmeasured.flac", true, null),
        ];
        foreach (var (file, audio, first) in media)
        {
            OfflineLibraries.Write(root, file, audio ? TaggedAudioAcceptanceTests.Flac([]) : [0x1A, 0x45, 0xDF, 0xA3]);
            OfflineLibraries.Write(root, file + ".probe.json", audio ? AudioProbe(first) : VideoProbe(first));
        }

        for (var i = 0; i < _strm.Length; i++)
        {
            OfflineLibraries.Write(root, $"streams/Stream {i + 1} (201{i})/Stream {i + 1} (201{i}).strm", "#a comment\n\n" + _strm[i] + "\n");
        }

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Changing Movies", "movies", Path.Combine(root, "movies"));
        await OfflineLibraries.AddAsync(_factory, client, "Changing Music", "music", Path.Combine(root, "music"));
        await OfflineLibraries.AddAsync(_factory, client, "Stream Files", "movies", Path.Combine(root, "streams"));
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
        await RecordAsync("after the scan");

        // Every probe now answers 90 s (audio 20 s); only some files give a reason to ask again.
        foreach (var (file, audio, _) in media)
        {
            OfflineLibraries.Write(root, file + ".probe.json", audio ? AudioProbe(20) : VideoProbe(90));
        }

        foreach (var file in new[] { "movies/Modified (2002)/Modified (2002).mkv", "movies/Image (2006)/Image (2006).iso" })
        {
            var path = Path.Combine(root, file);
            File.SetLastWriteTimeUtc(path, File.GetLastWriteTimeUtc(path).AddHours(1));
        }

        OfflineLibraries.Write(root, "movies/Subtitled (2003)/Subtitled (2003).eng.srt", "1\n00:00:01,000 --> 00:00:02,000\nHello\n");
        OfflineLibraries.Write(root, "movies/Dubbed (2004)/Dubbed (2004).deu.mka", "not real audio");
        OfflineLibraries.Write(root, "music/Artist/Album/02 - lyrics.lrc", "[00:01.00]A line\n");

        var items = await ItemsAsync();
        await _factory.WhileRefreshingAsync(async () =>
        {
            foreach (var item in items.Where(i => !i["Path"]!.GetValue<string>().EndsWith(".strm", StringComparison.Ordinal)))
            {
                using (await client.PostAsync(new Uri($"/Items/{item["Id"]}/Refresh?metadataRefreshMode=Default&imageRefreshMode=None", UriKind.Relative), null, token))
                {
                }
            }
        });
        await RecordAsync("after a default refresh");

        recorder.Verify(Suite, "probe-changes");

        async Task<JsonObject[]> ItemsAsync()
            => JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie,Audio&fields=Path,MediaSources,MediaStreams&enableImages=false", token))!["Items"]!.AsArray()
                .OfType<JsonObject>()
                .Where(i => i["Path"]?.GetValue<string>().StartsWith(root, StringComparison.Ordinal) == true)
                .OrderBy(i => i["Path"]!.GetValue<string>(), StringComparer.Ordinal)
                .ToArray();

        async Task RecordAsync(string stage)
        {
            recorder.Note($"== {stage}");
            foreach (var item in await ItemsAsync())
            {
                var source = (item["MediaSources"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault();
                var streams = (item["MediaStreams"] as JsonArray ?? []).OfType<JsonObject>().Select(s => $"{s["Type"]}{(s["IsExternal"]?.GetValue<bool>() == true ? " (external)" : string.Empty)}");
                var sourcePath = source?["Path"]?.GetValue<string>() ?? "-";
                if (sourcePath.StartsWith(root, StringComparison.Ordinal))
                {
                    sourcePath = "the file";
                }

                recorder.Note($"{Path.GetRelativePath(root, item["Path"]!.GetValue<string>()).Replace('\\', '/')}: run time {item["RunTimeTicks"]?.ToString() ?? "-"}, source {sourcePath}, protocol {source?["Protocol"]?.ToString() ?? "-"}, streams [{string.Join(", ", streams)}]");
            }
        }
    }

#pragma warning disable CA1034 // Nested types should not be visible: the fixture belongs to this suite alone.
    /// <summary>
    /// The acceptance server of this suite alone, as its media encoder runs the stand-in for ffprobe.
    /// </summary>
    public sealed class ProbeChangesFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034
}
