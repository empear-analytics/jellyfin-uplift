using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Jellyfin.MediaEncoding.Hls.ScheduledTasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Keyframes, and the HLS playlists the server cuts by them: the keyframe extraction task, which
/// asks ffprobe for each video's keyframes (the stand-in prints "&lt;file&gt;.keyframes"), and the
/// main playlist of a remuxed stream before and after the task. Cases: keyframes with a stream
/// duration, keyframes with only a format duration, packets without keyframes, a file ffprobe
/// cannot read, and an MP4, whose extension is not one the playlist may use keyframes for.
/// Recorded: the segment lengths of each playlist.
/// </summary>
public sealed class KeyframesAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "Keyframes";

    private const string Probe = """
        { "streams": [
          { "index": 0, "codec_name": "h264", "codec_type": "video", "width": 1280, "height": 720, "r_frame_rate": "24/1", "avg_frame_rate": "24/1", "pix_fmt": "yuv420p", "profile": "High", "level": 41 },
          { "index": 1, "codec_name": "aac", "codec_type": "audio", "channels": 2, "sample_rate": "48000" } ],
          "format": { "format_name": "matroska,webm", "duration": "20", "bit_rate": "4000000" } }
        """;

    private readonly AcceptanceApplicationFactory _factory;

    public KeyframesAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Keyframes_MatchRecording()
    {
        var tools = await StandInFfmpegAcceptanceTests.PrepareAsync(_factory);
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        recorder.Note($"stand-in ffmpeg taken: {StandInFfmpegAcceptanceTests.Activate(_factory, tools)}");
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "keyframes-" + Path.GetFileName(_factory.Root));

        void Movie(string name, string extension, string? keyframes)
        {
            var relative = $"{name}/{name}{extension}";
            OfflineLibraries.Write(root, relative);
            OfflineLibraries.Write(root, relative + ".probe.json", Probe);
            if (keyframes is not null)
            {
                OfflineLibraries.Write(root, relative + ".keyframes", keyframes.ReplaceLineEndings("\n"));
            }
        }

        const string Keyed = """
            packet,0.000000,K_
            packet,0.041000,__
            packet,2.500000,K_
            packet,7.000000,K__
            packet,9.500000,K_
            packet,not a time,K_
            packet,15.000000,K_

            stream,20.000000
            format,21.000000
            """;
        Movie("Keyed (2020)", ".mkv", Keyed);
        Movie("Format Duration (2020)", ".mkv", "packet,0.000000,K_\npacket,4.000000,K_\nstream,N/A\nformat,12.500000\n");
        Movie("No Keyframes (2020)", ".mkv", "packet,0.000000,__\npacket,1.000000,__\nstream,20.000000\n");
        Movie("Unreadable (2020)", ".mkv", null);
        Movie("Keyed Mp4 (2020)", ".mp4", Keyed);

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Keyframe Movies", "movies", root);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var items = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie&fields=Path", token))!["Items"]!.AsArray()
            .OfType<JsonObject>()
            .Where(m => m["Path"]!.GetValue<string>().StartsWith(root, StringComparison.Ordinal))
            .OrderBy(m => m["Name"]!.GetValue<string>(), StringComparer.Ordinal)
            .ToList();
        recorder.Note($"movies: {string.Join(", ", items.Select(m => m["Name"]))}");

        async Task PlaylistsAsync(string stage)
        {
            recorder.Note($"-- {stage}");
            foreach (var item in items)
            {
                var id = item["Id"]!.GetValue<string>();
                using var response = await client.GetAsync(new Uri($"/Videos/{id}/main.m3u8?MediaSourceId={id}&PlaySessionId=kf&DeviceId=69420&VideoCodec=h264&AudioCodec=aac&SegmentContainer=ts&AllowVideoStreamCopy=true&AllowAudioStreamCopy=true&SegmentLength=3", UriKind.Relative), token);
                var body = await response.Content.ReadAsStringAsync(token);
                var lengths = body.Split('\n')
                    .Where(l => l.StartsWith("#EXTINF:", StringComparison.Ordinal))
                    .Select(l => l["#EXTINF:".Length..].Split(',')[0]);
                recorder.Note($"{item["Name"]}: {(int)response.StatusCode}, segments {string.Join(" ", lengths)}");
            }
        }

        await PlaylistsAsync("before the keyframe extraction task");
        await _factory.RunTaskAsync<KeyframeExtractionScheduledTask>();
        await PlaylistsAsync("after it");

        recorder.Verify(Suite, "flow-keyframes");
    }
}
