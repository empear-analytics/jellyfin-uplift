using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// What the server takes from the tags ffprobe reports for videos: an MP4 with iTunes metadata
/// (cast, crew, studio and rating), Windows Media Center recordings with their episode numbers in
/// the description, transport streams whose first bytes tell their timestamps, pixel formats
/// without a bit depth, anamorphic pictures, and subtitle and audio files next to a movie.
/// </summary>
/// <remarks>
/// The probe results come from the stand-in for ffprobe of <see cref="ProbedMediaAcceptanceTests"/>.
/// </remarks>
public sealed class ProbedVideoTagsAcceptanceTests : IClassFixture<ProbedVideoTagsAcceptanceTests.ProbedVideoTagsFactory>
{
    private const string Suite = "ProbedVideoTags";

    private const string ItunesPlist = "<?xml version=\\\"1.0\\\" encoding=\\\"UTF-8\\\"?>\\n<!DOCTYPE plist PUBLIC \\\"-//Apple//DTD PLIST 1.0//EN\\\" \\\"http://www.apple.com/DTDs/PropertyList-1.0.dtd\\\">\\n<plist version=\\\"1.0\\\">\\n<dict>\\n\\t<key>cast</key>\\n\\t<array>\\n\\t\\t<dict>\\n\\t\\t\\t<key>name</key>\\n\\t\\t\\t<string>First Actor</string>\\n\\t\\t</dict>\\n\\t\\t<dict>\\n\\t\\t\\t<key>name</key>\\n\\t\\t\\t<string>Second Actor</string>\\n\\t\\t</dict>\\n\\t</array>\\n\\t<key>directors</key>\\n\\t<array>\\n\\t\\t<dict>\\n\\t\\t\\t<key>name</key>\\n\\t\\t\\t<string>A Director</string>\\n\\t\\t</dict>\\n\\t</array>\\n\\t<key>screenwriters</key>\\n\\t<array>\\n\\t\\t<dict>\\n\\t\\t\\t<key>name</key>\\n\\t\\t\\t<string>A Writer</string>\\n\\t\\t</dict>\\n\\t</array>\\n\\t<key>producers</key>\\n\\t<array>\\n\\t\\t<dict>\\n\\t\\t\\t<key>name</key>\\n\\t\\t\\t<string>A Producer</string>\\n\\t\\t</dict>\\n\\t</array>\\n\\t<key>studio</key>\\n\\t<string>Plist Studio</string>\\n\\t<key>codirectors</key>\\n\\t<array/>\\n</dict>\\n</plist>\\n";

    private readonly ProbedVideoTagsFactory _factory;

    public ProbedVideoTagsAcceptanceTests(ProbedVideoTagsFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ProbedVideoTags_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "probed-tags-" + Path.GetFileName(_factory.Root));
        ProbedMediaAcceptanceTests.UseStandInProbe(_factory, root);

        void Probe(string relative, string video, string format)
        {
            OfflineLibraries.Write(root, relative + ".probe.json", $$"""{ "streams": [ {{video}} ], "format": {{format}} }""");
        }

        const string H264 = """{ "index": 0, "codec_name": "h264", "codec_type": "video", "width": 1920, "height": 1080, "pix_fmt": "yuv420p", "r_frame_rate": "25/1" }""";
        const string Aac = """{ "index": 1, "codec_name": "aac", "codec_type": "audio", "channels": 2, "sample_rate": "48000" }""";

        OfflineLibraries.Write(root, "Itunes Movie (2015)/Itunes Movie (2015).mp4");
        Probe("Itunes Movie (2015)/Itunes Movie (2015).mp4", H264 + ", " + Aac, $$"""{ "format_name": "mov,mp4,m4a,3gp,3g2,mj2", "duration": "100.5", "tags": { "iTunMOVI": "{{ItunesPlist}}", "iTunEXTC": "mpaa|PG-13|300|For some peril", "copyright": "Copyright Studio", "stereo_mode": "left_right" } }""");

        OfflineLibraries.Write(root, "Broken Plist (2016)/Broken Plist (2016).mp4");
        Probe("Broken Plist (2016)/Broken Plist (2016).mp4", H264, """{ "format_name": "mov,mp4,m4a,3gp,3g2,mj2", "duration": "10", "tags": { "iTunMOVI": "<", "iTunEXTC": "mpaa" } }""");

        const string Mpeg2 = """{ "index": 0, "codec_name": "mpeg2video", "codec_type": "video", "width": 720, "height": 576, "sample_aspect_ratio": "64:45", "display_aspect_ratio": "16:9", "field_order": "tb", "r_frame_rate": "25/1" }""";
        OfflineLibraries.Write(root, "Numbered Recording (2010)/Numbered Recording (2010).wtv");
        Probe("Numbered Recording (2010)/Numbered Recording (2010).wtv", Mpeg2, """{ "format_name": "wtv", "duration": "3600", "tags": { "WM/Genre": "Drama;Science Fiction", "WM/ParentalRating": "TV-PG", "WM/MediaCredits": "First Actor;Second Actor/Third Actor", "WM/OriginalReleaseTime": "2010", "WM/MediaOriginalBroadcastDateTime": "2010-05-14T19:00:00Z", "WM/SubTitleDescription": "4/13. The Wife: Science fiction drama in space." } }""");

        OfflineLibraries.Write(root, "Commented Recording (2011)/Commented Recording (2011).wtv");
        Probe("Commented Recording (2011)/Commented Recording (2011).wtv", Mpeg2, """{ "format_name": "wtv", "duration": "1800", "tags": { "WM/SubTitleDescription": "Bedtime Hour. The Mystery: Animated adventures of two friends." } }""");

        OfflineLibraries.Write(root, "Subtitled Recording (2012)/Subtitled Recording (2012).wtv");
        Probe("Subtitled Recording (2012)/Subtitled Recording (2012).wtv", Mpeg2, """{ "format_name": "wtv", "duration": "1800", "tags": { "WM/SubTitle": "The Given Subtitle", "WM/SubTitleDescription": "The Given Subtitle: A plain description.", "WM/OriginalReleaseTime": "0" } }""");

        void Stream(string name, byte[] head)
        {
            OfflineLibraries.Write(root, $"{name}/{name}.ts", head);
            Probe($"{name}/{name}.ts", H264, """{ "format_name": "mpegts", "duration": "60" }""");
        }

        byte[] Packet(byte first, byte fourth, byte last)
        {
            var bytes = new byte[300];
            bytes[0] = first;
            bytes[4] = fourth;
            bytes[196] = last;
            return bytes;
        }

        Stream("Plain Stream (2001)", Packet(71, 0, 0));
        Stream("Zero Stream (2002)", Packet(0, 71, 71));
        Stream("Valid Stream (2003)", Packet(1, 71, 71));
        Stream("Odd Stream (2004)", Packet(1, 71, 0));
        Stream("Short Stream (2005)", [1, 2, 3]);

        void Picture(string name, string video)
        {
            OfflineLibraries.Write(root, $"{name}/{name}.mkv");
            Probe($"{name}/{name}.mkv", video, """{ "format_name": "matroska,webm", "duration": "60" }""");
        }

        Picture("Ten Bit (2006)", """{ "index": 0, "codec_name": "hevc", "codec_type": "video", "width": 1920, "height": 800, "pix_fmt": "yuv444p10le", "sample_aspect_ratio": "1:1" }""");
        Picture("Twelve Bit (2007)", """{ "index": 0, "codec_name": "hevc", "codec_type": "video", "width": 1920, "height": 1080, "pix_fmt": "yuv420p12le", "sample_aspect_ratio": "0:1", "display_aspect_ratio": "0:1" }""");
        Picture("Eight Bit (2008)", """{ "index": 0, "codec_name": "h264", "codec_type": "video", "width": 1440, "height": 1080, "pix_fmt": "yuv444p", "sample_aspect_ratio": "0:1", "display_aspect_ratio": "16:9" }""");
        Picture("Unknown Pixels (2009)", """{ "index": 0, "codec_name": "vp9", "codec_type": "video", "width": 1280, "height": 720, "pix_fmt": "gbrp", "sample_aspect_ratio": "0:1", "display_aspect_ratio": "16:9" }""");

        Picture("With Extras (2014)", H264 + ", " + Aac);
        OfflineLibraries.Write(root, "With Extras (2014)/With Extras (2014).en.forced.srt", "1\n00:00:01,000 --> 00:00:02,000\nHello\n");
        OfflineLibraries.Write(root, "With Extras (2014)/With Extras (2014).en.forced.srt.probe.json", """{ "streams": [ { "index": 0, "codec_name": "subrip", "codec_type": "subtitle", "tags": { "language": "eng", "title": "From the probe" } } ], "format": { "format_name": "srt" } }""");
        OfflineLibraries.Write(root, "With Extras (2014)/With Extras (2014).de.ass", "[Script Info]\n");
        OfflineLibraries.Write(root, "With Extras (2014)/With Extras (2014).sv.commentary.mka");
        OfflineLibraries.Write(root, "With Extras (2014)/With Extras (2014).sv.commentary.mka.probe.json", """{ "streams": [ { "index": 0, "codec_name": "opus", "codec_type": "audio", "channels": 2, "sample_rate": "48000", "tags": { "language": "swe", "title": "Commentary" } } ], "format": { "format_name": "matroska,webm", "duration": "60" } }""");

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Probed Tags", "movies", root);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var items = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie&fields=Path,MediaStreams,MediaSources,Genres,Overview,People,Studios,ProductionYear,PremiereDate,OfficialRating&enableImages=false", token))!["Items"]!.AsArray()
            .OfType<JsonObject>()
            .Where(i => i["Path"]?.GetValue<string>().StartsWith(root, StringComparison.Ordinal) == true)
            .OrderBy(i => i["Path"]!.GetValue<string>(), StringComparer.Ordinal)
            .ToList();
        foreach (var item in items)
        {
            var source = (item["MediaSources"] as JsonArray)?.FirstOrDefault();
            recorder.Note($"-- {Path.GetFileName(item["Path"]!.GetValue<string>())}");
            recorder.Note($"name \"{item["Name"]}\", year {item["ProductionYear"]?.ToString() ?? "-"}, premiere {item["PremiereDate"]?.ToString() ?? "-"}, rating {item["OfficialRating"]?.ToString() ?? "-"}, numbers {item["ParentIndexNumber"]?.ToString() ?? "-"}/{item["IndexNumber"]?.ToString() ?? "-"}, 3D {item["Video3DFormat"]?.ToString() ?? "-"}, timestamp {source?["Timestamp"]?.ToString() ?? "-"}, container {source?["Container"]?.ToString() ?? "-"}");
            recorder.Note($"overview \"{item["Overview"]?.ToString() ?? "-"}\", genres [{string.Join(", ", (item["Genres"] as JsonArray ?? []).Select(g => g!.ToString()))}], studios [{string.Join(", ", (item["Studios"] as JsonArray ?? []).Select(s => s!["Name"]!.ToString()))}]");
            recorder.Note($"people [{string.Join(", ", (item["People"] as JsonArray ?? []).Select(p => $"{p!["Name"]} ({p["Type"]})"))}]");
            foreach (var stream in (item["MediaStreams"] as JsonArray ?? []).OfType<JsonObject>())
            {
                var fields = new[] { "Type", "Codec", "Language", "Title", "DisplayTitle", "Width", "Height", "BitDepth", "AspectRatio", "IsAnamorphic", "IsInterlaced", "IsForced", "IsExternal" }
                    .Where(f => stream[f] is not null)
                    .Select(f => $"{f}={stream[f]}");
                recorder.Note($"  stream {stream["Index"]}: {string.Join(", ", fields)}");
            }
        }

        recorder.Verify(Suite, "flow-probed-video-tags");
    }

#pragma warning disable CA1034 // Nested types should not be visible: the fixture belongs to this suite alone.
    /// <summary>
    /// The acceptance server of this suite alone, as its media encoder runs the stand-in for ffprobe.
    /// </summary>
    public sealed class ProbedVideoTagsFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034
}
