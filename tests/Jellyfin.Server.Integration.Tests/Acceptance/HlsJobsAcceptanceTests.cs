using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.MediaEncoding.Transcoding;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// HLS segments made by the server's own transcode manager: segments of a video asked for in
/// order, one past the end of what ffmpeg made, one far ahead (which starts ffmpeg again at
/// that segment) and one behind; fMP4 segments with their init file; a transcode kept running
/// while it is pinged and stopped; a failing ffmpeg; audio segments; and a live playlist.
/// Recorded: what each request answers.
/// </summary>
/// <remarks>
/// The ffmpeg and ffprobe are the stand-ins of <see cref="StandInFfmpegAcceptanceTests"/>; for
/// HLS the stand-in ffmpeg writes four segments from the start number it is given, each holding
/// "segment &lt;n&gt; of &lt;input name&gt;", and a playlist of them.
/// </remarks>
public sealed partial class HlsJobsAcceptanceTests : IClassFixture<HlsJobsAcceptanceTests.HlsJobsFactory>
{
    private const string Suite = "HlsJobs";

    private readonly HlsJobsFactory _factory;

    public HlsJobsAcceptanceTests(HlsJobsFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task HlsJobs_MatchRecording()
    {
        var tools = await StandInFfmpegAcceptanceTests.PrepareAsync(_factory);
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        recorder.Note($"stand-in ffmpeg taken: {StandInFfmpegAcceptanceTests.Activate(_factory, tools)}");
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "hls-" + Path.GetFileName(_factory.Root));

        void Movie(string name, string mode)
        {
            var relative = $"movies/{name}/{name}.mkv";
            OfflineLibraries.Write(root, relative);
            OfflineLibraries.Write(root, relative + ".transcode", mode);
            OfflineLibraries.Write(root, relative + ".probe.json", """
                { "streams": [
                  { "index": 0, "codec_name": "h264", "codec_type": "video", "width": 1280, "height": 720, "r_frame_rate": "24/1", "avg_frame_rate": "24/1", "pix_fmt": "yuv420p", "profile": "High", "level": 41 },
                  { "index": 1, "codec_name": "aac", "codec_type": "audio", "channels": 2, "sample_rate": "48000", "tags": { "language": "eng" } } ],
                  "format": { "format_name": "matroska,webm", "duration": "60", "bit_rate": "4000000" } }
                """);
        }

        Movie("Segmented (2020)", "ok");
        Movie("Held (2021)", "hold");
        Movie("Failing (2022)", "fail");
        OfflineLibraries.Write(root, "music/Artist/Album/01 - Song.flac", TaggedAudioAcceptanceTests.Flac([("TITLE", "Song"), ("ARTIST", "Artist"), ("ALBUM", "Album")]));
        OfflineLibraries.Write(root, "music/Artist/Album/01 - Song.flac.transcode", "ok");
        OfflineLibraries.Write(root, "music/Artist/Album/01 - Song.flac.probe.json", """
            { "streams": [ { "index": 0, "codec_name": "flac", "codec_type": "audio", "channels": 2, "sample_rate": "44100" } ],
              "format": { "format_name": "flac", "duration": "60", "bit_rate": "900000", "tags": { "TITLE": "Song", "ARTIST": "Artist", "ALBUM": "Album" } } }
            """);

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "HLS Movies", "movies", Path.Combine(root, "movies"));
        await OfflineLibraries.AddAsync(_factory, client, "HLS Music", "music", Path.Combine(root, "music"));
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var items = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie,Audio&fields=Path", token))!["Items"]!.AsArray()
            .OfType<JsonObject>()
            .Where(m => m["Path"]!.GetValue<string>().StartsWith(root, StringComparison.Ordinal))
            .ToDictionary(m => m["Name"]!.GetValue<string>(), m => m["Id"]!.GetValue<string>(), StringComparer.Ordinal);
        recorder.Note($"items: {string.Join(", ", items.Keys.Order(StringComparer.Ordinal))}");

        string Query(string name, string session, string container = "ts")
            => $"MediaSourceId={items[name]}&PlaySessionId={session}&DeviceId=69420&VideoCodec=hevc&AudioCodec=aac&SegmentContainer={container}&runtimeTicks=0&actualSegmentLengthTicks=60000000";

        var segmented = items["Segmented (2020)"];
        await GetAsync(client, recorder, "Segmented, main playlist", $"/Videos/{segmented}/main.m3u8?{Query("Segmented (2020)", "seg")}");
        foreach (var segment in new[] { 0, 1, 3, 4, 9, 12, 2 })
        {
            await GetAsync(client, recorder, $"Segmented, segment {segment}", $"/Videos/{segmented}/hls1/main/{segment}.ts?{Query("Segmented (2020)", "seg")}");
        }

        // Invariant: a culture such as sv-SE writes -1 with a Unicode minus sign.
        foreach (var segment in new[] { "-1", "0", "1" })
        {
            await GetAsync(client, recorder, $"Segmented, fMP4 segment {segment}", $"/Videos/{segmented}/hls1/main/{segment}.mp4?{Query("Segmented (2020)", "fmp4", "mp4")}");
        }

        await GetAsync(client, recorder, "Segmented, a segment with a start time", $"/Videos/{segmented}/hls1/main/0.ts?{Query("Segmented (2020)", "start")}&startTimeTicks=10000000");

        var held = items["Held (2021)"];
        await GetAsync(client, recorder, "Held, segment 0", $"/Videos/{held}/hls1/main/0.ts?{Query("Held (2021)", "held")}");
        await GetAsync(client, recorder, "Held, segment 1", $"/Videos/{held}/hls1/main/1.ts?{Query("Held (2021)", "held")}");
        using (var ping = await client.PostAsync(new Uri("/Sessions/Playing/Ping?playSessionId=held", UriKind.Relative), null, token))
        {
            recorder.Note($"Held, ping: {(int)ping.StatusCode}");
        }

        using (var stop = await client.DeleteAsync(new Uri("/Videos/ActiveEncodings?deviceId=69420&playSessionId=held", UriKind.Relative), token))
        {
            recorder.Note($"Held, stop the encoding: {(int)stop.StatusCode}");
        }

        await GetAsync(client, recorder, "Held, segment 2 after the stop", $"/Videos/{held}/hls1/main/2.ts?{Query("Held (2021)", "held")}");
        using (var stop = await client.DeleteAsync(new Uri("/Videos/ActiveEncodings?deviceId=69420&playSessionId=held", UriKind.Relative), token))
        {
            recorder.Note($"Held, stop the encoding again: {(int)stop.StatusCode}");
        }

        await GetAsync(client, recorder, "Failing, segment 0", $"/Videos/{items["Failing (2022)"]}/hls1/main/0.ts?{Query("Failing (2022)", "failing")}");

        var song = items["Song"];
        var audioQuery = $"MediaSourceId={song}&PlaySessionId=song&DeviceId=69420&AudioCodec=aac&SegmentContainer=ts&runtimeTicks=0&actualSegmentLengthTicks=60000000";
        await GetAsync(client, recorder, "Song, main playlist", $"/Audio/{song}/main.m3u8?{audioQuery}");
        await GetAsync(client, recorder, "Song, segment 0", $"/Audio/{song}/hls1/main/0.ts?{audioQuery}");
        await GetAsync(client, recorder, "Song, segment 3", $"/Audio/{song}/hls1/main/3.ts?{audioQuery}");

        await GetAsync(client, recorder, "Segmented, live playlist", $"/Videos/{segmented}/live.m3u8?MediaSourceId={segmented}&PlaySessionId=live&DeviceId=69420&VideoCodec=hevc&AudioCodec=aac&SegmentContainer=ts");

        recorder.Verify(Suite, "flow-hls-jobs");
    }

    private static async Task GetAsync(HttpClient client, HttpRecorder recorder, string title, string url)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            using var response = await client.GetAsync(new Uri(url, UriKind.Relative), timeout.Token);
            var body = await response.Content.ReadAsStringAsync(timeout.Token);
            var lines = body.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(l => Hash().Replace(l.Contains('?', StringComparison.Ordinal) ? l[..l.IndexOf('?', StringComparison.Ordinal)] + "?..." : l, "<hash>"))
                .ToList();
            var shown = !response.IsSuccessStatusCode
                ? body.Length + " bytes"
                : lines.FirstOrDefault() == "#EXTM3U"
                    ? $"{string.Join(" | ", lines.Where(l => l.StartsWith("#EXT-X", StringComparison.Ordinal)))} | {lines.Count(l => l.StartsWith("#EXTINF", StringComparison.Ordinal))} segments, first {lines.FirstOrDefault(l => !l.StartsWith('#')) ?? "-"}, last {lines.LastOrDefault(l => !l.StartsWith('#')) ?? "-"}"
                    : string.Join(" | ", lines);
            recorder.Note($"{title}: {(int)response.StatusCode}, {response.Content.Headers.ContentType?.ToString() ?? "-"}, {shown}");
        }
        catch (OperationCanceledException) when (!TestContext.Current.CancellationToken.IsCancellationRequested)
        {
            recorder.Note($"{title}: no answer within 30 s");
        }
    }

    [GeneratedRegex("[0-9a-f]{32}")]
    private static partial Regex Hash();

#pragma warning disable CA1034 // Nested types should not be visible: the fixture belongs to this suite alone.
    /// <summary>
    /// The acceptance server of this suite alone: it takes the stand-in for ffmpeg as its ffmpeg,
    /// and the server's own transcode manager starts it.
    /// </summary>
    public sealed class HlsJobsFactory : AcceptanceApplicationFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services => services.AddSingleton<ITranscodeManager>(sp => sp.GetRequiredService<TranscodeManager>()));
        }
    }
#pragma warning restore CA1034
}
