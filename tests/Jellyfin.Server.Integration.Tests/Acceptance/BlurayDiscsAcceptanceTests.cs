using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// What the server reads from a Blu-ray folder's playlists and clip information: which playlist
/// counts (the longest that does not loop), its run time and chapters (a chapter less than a
/// second before the end is left out), and its streams of each kind, with their codecs,
/// languages, picture sizes, frame rates, channels and sample rates; and a disc without a playlist.
/// </summary>
/// <remarks>
/// The playlist (.mpls) and clip information (.clpi) files are written here, as small as the
/// reader takes them; the stream files (.m2ts) are not real media. The stand-in for ffprobe of
/// <see cref="ProbedMediaAcceptanceTests"/> reports only a sound track for the first stream file
/// of a playlist, so what the server keeps of the picture comes from the disc.
/// </remarks>
public sealed class BlurayDiscsAcceptanceTests : IClassFixture<BlurayDiscsAcceptanceTests.BlurayDiscsFactory>
{
    private const string Suite = "BlurayDiscs";

    private const string Probe = """{ "streams": [ { "index": 0, "codec_name": "ac3", "codec_type": "audio", "channels": 2, "sample_rate": "48000" } ], "format": { "format_name": "mpegts", "duration": "10.0", "size": "1000" } }""";

    private readonly BlurayDiscsFactory _factory;

    public BlurayDiscsAcceptanceTests(BlurayDiscsFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task BlurayDiscs_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "bluraydiscs-" + Path.GetFileName(_factory.Root));
        ProbedMediaAcceptanceTests.UseStandInProbe(_factory, root);

        Disc(
            "Feature Disc (2010)",
            new()
            {
                ["00001"] = [Video(0x1011, 0x1b, 6, 1), Audio(0x1100, 0x84, 6, 1, "eng"), Audio(0x1101, 0x86, 3, 4, "ger"), Audio(0x1A00, 0xA1, 3, 1, "fre"), Graphics(0x1200, "swe"), Text(0x1800, "fin")],
                ["00002"] = [Video(0x1011, 0x02, 1, 4), Audio(0x1100, 0x80, 3, 1, "eng")],
            },
            new()
            {
                ["00001"] = ([("00001", 0, 600)], [(0, 0), (0, 300), (0, 599.5)]),
                ["00002"] = ([("00001", 0, 500), ("00001", 0, 500)], []),
                ["00003"] = ([("00002", 0, 60)], []),
            });
        Disc(
            "Vc1 Disc (2011)",
            new()
            {
                ["00007"] = [Video(0x1011, 0xea, 4, 4), Audio(0x1100, 0x82, 3, 1, "jpn"), Audio(0x1101, 0x85, 6, 5, "kor"), Audio(0x1A00, 0xA2, 1, 1, "ita")],
            },
            new()
            {
                ["00001"] = ([("00007", 45, 165)], [(0, 45), (0, 105)]),
            });
        Disc(
            "Old Disc (2012)",
            new()
            {
                ["00003"] = [Video(0x1011, 0x01, 2, 3), Video(0x1012, 0x02, 3, 7), Audio(0x1100, 0x83, 6, 1, "spa")],
                ["00004"] = [Audio(0x1100, 0x81, 1, 1, "dan")],
            },
            new()
            {
                ["00002"] = ([("00003", 0, 90), ("00004", 0, 30)], [(0, 0), (1, 10)]),
            });
        Disc("Unplayable Disc (2013)", new() { ["00001"] = [Video(0x1011, 0x1b, 6, 1)] }, []);

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Bluray Movies", "movies", root);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var movies = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie&fields=Path,MediaStreams,Chapters&enableImages=false&sortBy=SortName", token))!["Items"]!.AsArray()
            .OfType<JsonObject>()
            .Where(i => i["Path"]?.GetValue<string>().StartsWith(root, StringComparison.Ordinal) == true)
            .ToList();
        foreach (var movie in movies)
        {
            recorder.Note($"-- {movie["Name"]}: video type {movie["VideoType"]?.ToString() ?? "-"}, run time {movie["RunTimeTicks"]?.ToString() ?? "-"}");
            foreach (var stream in (movie["MediaStreams"] as JsonArray ?? []).OfType<JsonObject>())
            {
                var fields = new[] { "Index", "Type", "Codec", "Language", "Width", "Height", "BitRate", "IsInterlaced", "AverageFrameRate", "RealFrameRate", "ChannelLayout", "Channels", "SampleRate" }
                    .Where(f => stream[f] is not null)
                    .Select(f => $"{f}={stream[f]}");
                recorder.Note($"   stream {string.Join(" ", fields)}");
            }

            foreach (var chapter in (movie["Chapters"] as JsonArray ?? []).OfType<JsonObject>())
            {
                recorder.Note($"   chapter at {chapter["StartPositionTicks"]}");
            }
        }

        recorder.Verify(Suite, "bluray-discs");

        void Disc(string name, Dictionary<string, byte[][]> clips, Dictionary<string, ((string Clip, double In, double Out)[] Items, (int Item, double At)[] Chapters)> playlists)
        {
            OfflineLibraries.Write(root, name + "/BDMV/index.bdmv", "INDX0200");
            Directory.CreateDirectory(Path.Combine(root, name, "BDMV", "PLAYLIST"));
            foreach (var (clip, streams) in clips)
            {
                OfflineLibraries.Write(root, $"{name}/BDMV/CLIPINF/{clip}.clpi", ClipInfo(streams));
                OfflineLibraries.Write(root, $"{name}/BDMV/STREAM/{clip}.m2ts", [0x00, 0x00, 0x01, 0xBA]);
                OfflineLibraries.Write(root, $"{name}/BDMV/STREAM/{clip}.m2ts.probe.json", Probe);
            }

            foreach (var (playlist, (items, chapters)) in playlists)
            {
                OfflineLibraries.Write(root, $"{name}/BDMV/PLAYLIST/{playlist}.mpls", Playlist(items, chapters));
            }
        }
    }

    /// <summary>
    /// A clip information entry for a picture: its stream type, video format and frame rate.
    /// </summary>
    private static byte[] Video(ushort pid, byte type, int format, int frameRate)
        => [(byte)(pid >> 8), (byte)pid, 3, type, (byte)((format << 4) | frameRate), 0x30];

    /// <summary>
    /// A clip information entry for sound: its stream type, channel layout, sample rate and language.
    /// </summary>
    private static byte[] Audio(ushort pid, byte type, int channels, int sampleRate, string language)
        => [(byte)(pid >> 8), (byte)pid, 5, type, (byte)((channels << 4) | sampleRate), .. Encoding.ASCII.GetBytes(language)];

    private static byte[] Graphics(ushort pid, string language)
        => [(byte)(pid >> 8), (byte)pid, 4, 0x90, .. Encoding.ASCII.GetBytes(language)];

    private static byte[] Text(ushort pid, string language)
        => [(byte)(pid >> 8), (byte)pid, 5, 0x92, 0x01, .. Encoding.ASCII.GetBytes(language)];

    private static byte[] ClipInfo(byte[][] streams)
    {
        var clip = new List<byte>(new byte[10]);
        clip[8] = (byte)streams.Length;
        foreach (var stream in streams)
        {
            clip.AddRange(stream);
        }

        var data = new List<byte>(Encoding.ASCII.GetBytes("HDMV0200"));
        data.AddRange(new byte[4]);
        data.AddRange(BigEndian(40));
        data.AddRange(new byte[40 - data.Count]);
        data.AddRange(BigEndian(clip.Count));
        data.AddRange(clip);
        return [.. data];
    }

    private static byte[] Playlist((string Clip, double In, double Out)[] items, (int Item, double At)[] chapters)
    {
        const int PlaylistOffset = 0x3A;
        var list = new List<byte>();
        list.AddRange(new byte[2]);
        list.AddRange(BigEndian16(items.Length));
        list.AddRange(new byte[2]);
        foreach (var (clip, start, end) in items)
        {
            var item = new List<byte>();
            item.AddRange(BigEndian16(48));
            item.AddRange(Encoding.ASCII.GetBytes(clip + "M2TS"));
            item.AddRange(new byte[3]);
            item.AddRange(BigEndian((int)(start * 45000)));
            item.AddRange(BigEndian((int)(end * 45000)));
            item.AddRange(new byte[50 - item.Count]);
            list.AddRange(item);
        }

        var marks = new List<byte>(BigEndian16(chapters.Length));
        foreach (var (index, at) in chapters)
        {
            var mark = new byte[14];
            mark[1] = 1;
            BinaryPrimitives.WriteUInt16BigEndian(mark.AsSpan(2), (ushort)index);
            BinaryPrimitives.WriteInt32BigEndian(mark.AsSpan(4), (int)((at + items[index].In) * 45000));
            marks.AddRange(mark);
        }

        var data = new List<byte>(Encoding.ASCII.GetBytes("MPLS0200"));
        var chaptersOffset = PlaylistOffset + 4 + list.Count;
        data.AddRange(BigEndian(PlaylistOffset));
        data.AddRange(BigEndian(chaptersOffset));
        data.AddRange(new byte[4]);
        data.AddRange(new byte[PlaylistOffset - data.Count]);
        data.AddRange(BigEndian(list.Count));
        data.AddRange(list);
        data.AddRange(BigEndian(marks.Count));
        data.AddRange(marks);
        return [.. data];
    }

    private static byte[] BigEndian(int value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(bytes, value);
        return bytes;
    }

    private static byte[] BigEndian16(int value)
    {
        var bytes = new byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(bytes, (ushort)value);
        return bytes;
    }

#pragma warning disable CA1034 // Nested types should not be visible: the fixture belongs to this suite alone.
    /// <summary>
    /// The acceptance server of this suite alone, as its media encoder runs the stand-in for ffprobe.
    /// </summary>
    public sealed class BlurayDiscsFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034
}
