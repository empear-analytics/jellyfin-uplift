using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// HLS segments of a video whose ffmpeg keeps running, as a player seeks: segment 0 starts
/// ffmpeg; one far ahead starts it again there; one behind starts it again there; one a little
/// ahead lets the running ffmpeg go on, and the request waits for it until the encoding is
/// stopped. The video's frame rate is 23.976, so the playlist's segment lengths are adjusted.
/// Recorded: the playlist and what each segment request answers.
/// </summary>
/// <remarks>
/// The server is that of <see cref="HlsJobsAcceptanceTests"/>: the ffmpeg and ffprobe are the
/// stand-ins of <see cref="StandInFfmpegAcceptanceTests"/>, and the server's own transcode
/// manager starts them. For HLS the stand-in writes four segments from the start number it is
/// given and then, here, waits until it is stopped.
/// </remarks>
public sealed class HlsSeekAcceptanceTests : IClassFixture<HlsJobsAcceptanceTests.HlsJobsFactory>
{
    private const string Suite = "HlsSeek";

    private readonly HlsJobsAcceptanceTests.HlsJobsFactory _factory;

    public HlsSeekAcceptanceTests(HlsJobsAcceptanceTests.HlsJobsFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task HlsSeek_MatchRecording()
    {
        var tools = await StandInFfmpegAcceptanceTests.PrepareAsync(_factory);
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        recorder.Note($"stand-in ffmpeg taken: {StandInFfmpegAcceptanceTests.Activate(_factory, tools)}");
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "hls-seek-" + Path.GetFileName(_factory.Root));

        const string Relative = "movies/Seek (2023)/Seek (2023).mkv";
        OfflineLibraries.Write(root, Relative);
        OfflineLibraries.Write(root, Relative + ".transcode", "hold");
        OfflineLibraries.Write(root, Relative + ".probe.json", """
            { "streams": [
              { "index": 0, "codec_name": "h264", "codec_type": "video", "width": 1920, "height": 1080, "r_frame_rate": "24000/1001", "avg_frame_rate": "24000/1001", "pix_fmt": "yuv420p", "profile": "High", "level": 41 },
              { "index": 1, "codec_name": "aac", "codec_type": "audio", "channels": 2, "sample_rate": "48000", "tags": { "language": "eng" } } ],
              "format": { "format_name": "matroska,webm", "duration": "600", "bit_rate": "4000000" } }
            """);

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Seek Movies", "movies", Path.Combine(root, "movies"));
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var id = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie&fields=Path", token))!["Items"]!.AsArray()
            .OfType<JsonObject>()
            .First(m => m["Path"]!.GetValue<string>().StartsWith(root, StringComparison.Ordinal))["Id"]!.GetValue<string>();
        var query = $"MediaSourceId={id}&PlaySessionId=seek&DeviceId=seek-device&VideoCodec=hevc&AudioCodec=aac&SegmentContainer=ts&runtimeTicks=0&actualSegmentLengthTicks=60000000";

        // The playlist: the segment lengths, adjusted for the fractional frame rate.
        // The server ends the playlist's lines with the platform's line ending.
        var playlist = (await client.GetStringAsync($"/Videos/{id}/main.m3u8?{query}", token)).ReplaceLineEndings("\n");
        var lengths = playlist.Split('\n').Where(l => l.StartsWith("#EXTINF", StringComparison.Ordinal)).ToList();
        recorder.Note($"playlist: {lengths.Count} segments, first {lengths.FirstOrDefault()}, last {lengths.LastOrDefault()}, target {playlist.Split('\n').FirstOrDefault(l => l.StartsWith("#EXT-X-TARGETDURATION", StringComparison.Ordinal))}");

        async Task SegmentAsync(string title, int segment)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            try
            {
                using var response = await client.GetAsync(new Uri($"/Videos/{id}/hls1/main/{segment}.ts?{query}", UriKind.Relative), timeout.Token);
                var body = (await response.Content.ReadAsStringAsync(timeout.Token)).Trim();
                recorder.Note($"{title}: {(int)response.StatusCode}, {(response.IsSuccessStatusCode ? body : body.Length + " bytes")}");
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                recorder.Note($"{title}: no answer within 30 s");
            }
        }

        await SegmentAsync("segment 0, starting ffmpeg", 0);
        await SegmentAsync("segment 2, already made", 2);
        await SegmentAsync("segment 20, far ahead", 20);
        await SegmentAsync("segment 10, behind", 10);

        // A little ahead of what the running ffmpeg has made: the request waits for it; stopping
        // the encoding ends the wait.
        var waiting = SegmentAsync("segment 15, a little ahead", 15);
        await Task.Delay(1500, token);
        using (var stop = await client.DeleteAsync(new Uri("/Videos/ActiveEncodings?deviceId=seek-device&playSessionId=seek", UriKind.Relative), token))
        {
            recorder.Note($"stop the encoding: {(int)stop.StatusCode}");
        }

        await waiting;
        await SegmentAsync("segment 11, after the stop", 11);
        using (var stop = await client.DeleteAsync(new Uri("/Videos/ActiveEncodings?deviceId=seek-device&playSessionId=seek", UriKind.Relative), token))
        {
            recorder.Note($"stop the encoding again: {(int)stop.StatusCode}");
        }

        recorder.Verify(Suite, "flow-hls-seek");
    }
}
