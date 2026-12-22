using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Jellyfin.MediaEncoding.Hls.ScheduledTasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Keyframes read from a Matroska file's own index (its cues) rather than from ffprobe: small
/// Matroska files with a SeekHead, Info, Tracks and Cues, made by the suite. Cases: Info before
/// Tracks, with the video as the second track and cues of the audio track among them; Tracks
/// before Info, with no duration; no video track; and a file whose segment does not start with
/// a SeekHead. The keyframe extraction task runs, and the HLS playlist of a remuxed stream is
/// asked for before and after. Recorded: the segment lengths of each playlist.
/// </summary>
/// <remarks>
/// The ffmpeg and ffprobe are the stand-ins of <see cref="StandInFfmpegAcceptanceTests"/>; the
/// probe of each file is a JSON file beside it, and the stand-in ffprobe has no keyframes for
/// any of them, so where the Matroska index cannot be read there are none.
/// </remarks>
public sealed class MatroskaCuesAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "MatroskaCues";

    private const string Probe = """
        { "streams": [
          { "index": 0, "codec_name": "h264", "codec_type": "video", "width": 1280, "height": 720, "r_frame_rate": "24/1", "avg_frame_rate": "24/1", "pix_fmt": "yuv420p", "profile": "High", "level": 41 },
          { "index": 1, "codec_name": "aac", "codec_type": "audio", "channels": 2, "sample_rate": "48000" } ],
          "format": { "format_name": "matroska,webm", "duration": "20", "bit_rate": "4000000" } }
        """;

    private readonly AcceptanceApplicationFactory _factory;

    public MatroskaCuesAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task MatroskaCues_MatchRecording()
    {
        var tools = await StandInFfmpegAcceptanceTests.PrepareAsync(_factory);
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        recorder.Note($"stand-in ffmpeg taken: {StandInFfmpegAcceptanceTests.Activate(_factory, tools)}");
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "matroska-cues-" + Path.GetFileName(_factory.Root));

        void Movie(string name, byte[] content)
        {
            var relative = $"{name}/{name}.mkv";
            OfflineLibraries.Write(root, relative, content);
            OfflineLibraries.Write(root, relative + ".probe.json", Probe);
        }

        // Cue times in milliseconds (the timestamp scale is a millisecond).
        var cues = new (ulong Time, ulong? Track)[] { (0, 2), (2500, 2), (5000, 1), (7000, 2), (9500, 2), (12000, null), (15000, 2) };
        Movie("Info First (2020)", Matroska(infoFirst: true, duration: 20000, tracks: [(1, 2), (2, 1)], cues));
        Movie("Tracks First (2020)", Matroska(infoFirst: false, duration: null, tracks: [(1, 1)], [(0, 1), (6000, 1), (12000, 1)]));
        Movie("No Video (2020)", Matroska(infoFirst: true, duration: 20000, tracks: [(1, 2)], [(0, 1)]));
        Movie("No SeekHead (2020)", Matroska(infoFirst: true, duration: 20000, tracks: [(1, 1)], [(0, 1)], seekHead: false));

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Cue Movies", "movies", root);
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
                using var response = await client.GetAsync(new Uri($"/Videos/{id}/main.m3u8?MediaSourceId={id}&PlaySessionId=cues&DeviceId=69420&VideoCodec=h264&AudioCodec=aac&SegmentContainer=ts&AllowVideoStreamCopy=true&AllowAudioStreamCopy=true&SegmentLength=3", UriKind.Relative), token);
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

        recorder.Verify(Suite, "flow-matroska-cues");
    }

    // A Matroska file of an EBML header and a segment holding a SeekHead (unless left out), an
    // Info, a Tracks and a Cues element, in that order or with Tracks before Info. No clusters.
    private static byte[] Matroska(bool infoFirst, double? duration, (ulong Number, ulong Type)[] tracks, (ulong Time, ulong? Track)[] cues, bool seekHead = true)
    {
        var info = Element(0x1549A966, [Element(0x2AD7B1, UInt(1_000_000)), .. duration is null ? Array.Empty<byte[]>() : [Element(0x4489, Float(duration.Value))]]);
        var trackList = Element(0x1654AE6B, tracks.Select(t => Element(0xAE, [Element(0xD7, UInt(t.Number)), Element(0x83, UInt(t.Type))])).ToArray());
        var cueList = Element(0x1C53BB6B, cues.Select(c => Element(0xBB, [
            Element(0xB3, UInt(c.Time)),
            Element(0xB7, c.Track is null ? [Element(0xF1, UInt(0))] : [Element(0xF7, UInt(c.Track.Value)), Element(0xF1, UInt(0))])])).ToArray());

        var body = infoFirst ? new[] { info, trackList, cueList } : [trackList, info, cueList];

        // The SeekHead's own length does not depend on the positions: they are written in eight bytes.
        byte[] Head(long infoAt, long tracksAt, long cuesAt) => Element(0x114D9B74, [
            Seek(0x1549A966, infoAt), Seek(0x1654AE6B, tracksAt), Seek(0x1C53BB6B, cuesAt)]);
        var headLength = seekHead ? Head(0, 0, 0).Length : 0;
        var positions = new Dictionary<byte[], long>();
        long at = headLength;
        foreach (var part in body)
        {
            positions[part] = at;
            at += part.Length;
        }

        var segment = seekHead ? [Head(positions[info], positions[trackList], positions[cueList]), .. body] : body;
        var header = Element(0x1A45DFA3, [Element(0x4282, Encoding.ASCII.GetBytes("matroska"))]);
        return [.. header, .. Element(0x18538067, segment)];
    }

    private static byte[] Seek(uint id, long position)
    {
        var idBytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(idBytes, id);
        var positionBytes = new byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(positionBytes, (ulong)position);
        return Element(0x4DBB, [Element(0x53AB, idBytes), Element(0x53AC, positionBytes)]);
    }

    private static byte[] Element(uint id, byte[][] children) => Element(id, children.SelectMany(c => c).ToArray());

    // An element: its id as written, then its size as an eight-byte variable-length integer.
    private static byte[] Element(uint id, byte[] payload)
    {
        var idBytes = BitConverter.GetBytes(id).Reverse().SkipWhile(b => b == 0).ToArray();
        var size = new byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(size, (ulong)payload.Length);
        size[0] = 0x01;
        return [.. idBytes, .. size, .. payload];
    }

    private static byte[] UInt(ulong value)
    {
        var bytes = new byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(bytes, value);
        return bytes;
    }

    private static byte[] Float(double value)
    {
        var bytes = new byte[8];
        BinaryPrimitives.WriteDoubleBigEndian(bytes, value);
        return bytes;
    }
}
