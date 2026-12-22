using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// What a probe makes of disc folders and of the dates and chapters in a file: Blu-ray discs whose
/// disc information leaves the video size, bitrate, run time or chapters out, has no video stream,
/// lists no playable file or cannot be read; a DVD whose title spans two VOB files; a video with a
/// single chapter while dummy chapters are on; and the years a movie and its extra take from the
/// container and from an NFO file.
/// </summary>
/// <remarks>
/// The files are not real media. The stand-in for ffprobe of <see cref="ProbedMediaAcceptanceTests"/>
/// answers with the .probe.json beside each file, and a stand-in for the Blu-ray examiner answers
/// for each disc folder by its name.
/// </remarks>
public sealed class DiscProbeAcceptanceTests : IClassFixture<DiscProbeAcceptanceTests.DiscProbeFactory>
{
    private const string Suite = "DiscProbe";

    private const string Hdr = """{ "index": 0, "codec_name": "hevc", "codec_type": "video", "width": 3840, "height": 2160, "bit_rate": "40000000", "color_range": "tv", "color_space": "bt2020nc", "color_transfer": "smpte2084", "color_primaries": "bt2020", "pix_fmt": "yuv420p10le", "bits_per_raw_sample": "10" }""";

    private const string Small = """{ "index": 0, "codec_name": "hevc", "codec_type": "video", "width": 1280, "height": 720, "bit_rate": "5000000", "pix_fmt": "yuv420p" }""";

    private const string Sd = """{ "index": 0, "codec_name": "mpeg2video", "codec_type": "video", "width": 720, "height": 576 }""";

    private const string Sound = """{ "index": 1, "codec_name": "ac3", "codec_type": "audio", "channels": 6, "sample_rate": "48000" }""";

    private const string Titled = """[ { "id": 0, "start_time": "0.000000", "end_time": "60.000000", "tags": { "title": "00:00:00.000" } }, { "id": 1, "start_time": "60.000000", "end_time": "120.000000", "tags": { "title": "Opening" } }, { "id": 2, "start_time": "120.000000", "end_time": "180.000000" } ]""";

    private static readonly (string File, string Probe)[] _media =
    [
        ("Full Disc (2001)/BDMV/STREAM/00001.m2ts", Probe([Hdr, Sound], "100.0", """[ { "id": 0, "start_time": "0.000000", "end_time": "100.000000", "tags": { "title": "From The File" } } ]""")),
        ("Full Disc (2001)/BDMV/STREAM/00002.m2ts", Probe([Hdr, Sound], "50.0")),
        ("Sized Disc (2002)/BDMV/STREAM/00001.m2ts", Probe([Small, Sound], "6000.0", Titled)),
        ("Picture Missing Disc (2003)/BDMV/STREAM/00001.m2ts", Probe([Small, Sound], "10.0")),
        ("Soundtrack Disc (2004)/BDMV/STREAM/00001.m2ts", Probe([Sound.Replace("\"index\": 1", "\"index\": 0", StringComparison.Ordinal)], "10.0")),
        ("Empty Disc (2005)/BDMV/STREAM/00001.m2ts", Probe([Small], "10.0")),
        ("Broken Disc (2006)/BDMV/STREAM/00001.m2ts", Probe([Small], "10.0")),
        ("Two Vob Dvd (2007)/VIDEO_TS/VTS_01_1.VOB", Probe([Sd, Sound], "60.0")),
        ("Two Vob Dvd (2007)/VIDEO_TS/VTS_01_2.VOB", Probe([Sd, Sound], "40.0")),
        ("One Chapter (2008)/One Chapter (2008).mkv", Probe([Small, Sound], "100.0", """[ { "id": 0, "start_time": "0.000000", "end_time": "100.000000", "tags": { "title": "Only" } } ]""")),
        ("Undated Film/Undated Film.mkv", Probe([Small, Sound], "100.0", tags: """{ "date": "1999" }""")),
        ("Undated Film/extras/Making Of.mkv", Probe([Small, Sound], "100.0", tags: """{ "date": "1999" }""")),
        ("Nfo Dated/Nfo Dated.mkv", Probe([Small, Sound], "100.0")),
    ];

    private readonly DiscProbeFactory _factory;

    public DiscProbeAcceptanceTests(DiscProbeFactory factory)
    {
        _factory = factory;
    }

    private static string Probe(string[] streams, string duration, string chapters = "[]", string tags = "{}")
        => $$"""
        { "streams": [ {{string.Join(", ", streams)}} ], "chapters": {{chapters}}, "format": { "format_name": "matroska", "duration": "{{duration}}", "size": "1000", "tags": {{tags}} } }
        """;

    private static void Resize(string[] files, long length)
    {
        foreach (var file in files)
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Write);
            stream.SetLength(length);
        }
    }

    [Fact]
    public async Task DiscProbe_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "discprobe-" + Path.GetFileName(_factory.Root));
        ProbedMediaAcceptanceTests.UseStandInProbe(_factory, root);

        foreach (var (file, probe) in _media)
        {
            OfflineLibraries.Write(root, file, [0x00, 0x00, 0x01, 0xBA]);
            OfflineLibraries.Write(root, file + ".probe.json", probe);
        }

        foreach (var disc in StandInBlurayExaminer.Discs)
        {
            OfflineLibraries.Write(root, disc + "/BDMV/index.bdmv", "INDX0200");
        }

        OfflineLibraries.Write(root, "Two Vob Dvd (2007)/VIDEO_TS/VIDEO_TS.IFO", "DVDVIDEO-VMG");
        OfflineLibraries.Write(root, "Two Vob Dvd (2007)/VIDEO_TS/VIDEO_TS.VOB", "menu");
        OfflineLibraries.Write(root, "Two Vob Dvd (2007)/VIDEO_TS/VTS_01_0.VOB", "title menu");
        // A DVD title only spans several VOB files when they are big (900 MB); the two are grown
        // without writing (sparse where the file system allows it) and shrunk again after the scan.
        string[] bigVobs = [Path.Combine(root, "Two Vob Dvd (2007)", "VIDEO_TS", "VTS_01_1.VOB"), Path.Combine(root, "Two Vob Dvd (2007)", "VIDEO_TS", "VTS_01_2.VOB")];
        Resize(bigVobs, 900L * 1024 * 1024);
        OfflineLibraries.Write(root, "Nfo Dated/movie.nfo", "<movie><title>Nfo Dated</title><year>1990</year><premiered>1995-06-07</premiered></movie>");

        var configuration = JsonNode.Parse(await client.GetStringAsync("/System/Configuration", token))!.AsObject();
        configuration["DummyChapterDuration"] = 30;
        using (var content = new StringContent(configuration.ToJsonString(), Encoding.UTF8, "application/json"))
        using (var response = await client.PostAsync(new Uri("/System/Configuration", UriKind.Relative), content, token))
        {
            recorder.Note($"dummy chapters every 30 s: {(int)response.StatusCode}");
        }

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Disc Movies", "movies", root);
        try
        {
            await _factory.ScanLibraryAsync();
            await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
        }
        finally
        {
            Resize(bigVobs, 4);
        }

        var movies = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie&fields=Path,MediaStreams,MediaSources,Chapters&enableImages=false&sortBy=SortName", token))!["Items"]!.AsArray()
            .OfType<JsonObject>()
            .Where(i => i["Path"]?.GetValue<string>().StartsWith(root, StringComparison.Ordinal) == true)
            .ToList();
        foreach (var movie in movies)
        {
            Describe(movie);
            var extras = JsonNode.Parse(await client.GetStringAsync($"/Items/{movie["Id"]}/SpecialFeatures?userId={user}", token))!.AsArray();
            foreach (var extra in extras.OfType<JsonObject>())
            {
                recorder.Note($"  extra {extra["Name"]}: year {extra["ProductionYear"]?.ToString() ?? "-"}");
            }
        }

        recorder.Verify(Suite, "disc-probe");

        void Describe(JsonObject item)
        {
            var source = (item["MediaSources"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault();
            recorder.Note($"-- {item["Name"]}: run time {item["RunTimeTicks"]?.ToString() ?? "-"}, year {item["ProductionYear"]?.ToString() ?? "-"}, size {source?["Size"]?.ToString() ?? "-"}");
            foreach (var stream in (item["MediaStreams"] as JsonArray ?? []).OfType<JsonObject>())
            {
                var fields = new[] { "Index", "Type", "Codec", "Language", "Width", "Height", "BitRate", "ColorRange", "ColorSpace", "ColorTransfer", "ColorPrimaries", "BitDepth", "PixelFormat", "IsExternal" }
                    .Where(f => stream[f] is not null)
                    .Select(f => $"{f}={stream[f]}");
                recorder.Note($"   stream {string.Join(" ", fields)}");
            }

            foreach (var chapter in (item["Chapters"] as JsonArray ?? []).OfType<JsonObject>())
            {
                recorder.Note($"   chapter at {chapter["StartPositionTicks"]}: {chapter["Name"]}");
            }
        }
    }

#pragma warning disable CA1034 // Nested types should not be visible: the fixture belongs to this suite alone.
    /// <summary>
    /// The acceptance server of this suite alone: its media encoder runs the stand-in for ffprobe,
    /// and its Blu-ray examiner is the stand-in below.
    /// </summary>
    public sealed class DiscProbeFactory : AcceptanceApplicationFactory
    {
        /// <inheritdoc />
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IBlurayExaminer>();
                services.AddSingleton<IBlurayExaminer, StandInBlurayExaminer>();
            });
        }
    }
#pragma warning restore CA1034

    /// <summary>
    /// A Blu-ray examiner that answers for each disc folder of this suite by its name.
    /// </summary>
    internal sealed class StandInBlurayExaminer : IBlurayExaminer
    {
        internal static readonly string[] Discs = ["Full Disc (2001)", "Sized Disc (2002)", "Picture Missing Disc (2003)", "Soundtrack Disc (2004)", "Empty Disc (2005)", "Broken Disc (2006)"];

        public BlurayDiscInfo GetDiscInfo(string path)
        {
            string Stream(string name) => Path.Combine(path, "BDMV", "STREAM", name);
            static MediaStream Video(string codec, int width, int height, int bitRate) => new() { Type = MediaStreamType.Video, Codec = codec, Width = width, Height = height, BitRate = bitRate };
            static MediaStream Audio() => new() { Type = MediaStreamType.Audio, Codec = "dts", Language = "eng", Channels = 6 };

            return Path.GetFileName(path) switch
            {
                "Full Disc (2001)" => new BlurayDiscInfo
                {
                    MediaStreams = [Video("h264", 0, 0, 0), Audio(), new MediaStream { Type = MediaStreamType.Subtitle, Codec = "pgssub", Language = "swe" }],
                    RunTimeTicks = TimeSpan.FromHours(2).Ticks,
                    Files = [Stream("00001.m2ts"), Stream("00002.m2ts")],
                    PlaylistName = "00800.mpls",
                    Chapters = [0, 300.5, 900],
                },
                "Sized Disc (2002)" => new BlurayDiscInfo
                {
                    MediaStreams = [Video("vc1", 1920, 1080, 25000000), Audio()],
                    RunTimeTicks = 0,
                    Files = [Stream("00001.m2ts")],
                    PlaylistName = "00001.mpls",
                    Chapters = null!,
                },
                "Picture Missing Disc (2003)" => new BlurayDiscInfo
                {
                    MediaStreams = [Audio()],
                    RunTimeTicks = TimeSpan.FromHours(1).Ticks,
                    Files = [Stream("00001.m2ts")],
                    PlaylistName = "00001.mpls",
                    Chapters = [],
                },
                "Soundtrack Disc (2004)" => new BlurayDiscInfo
                {
                    MediaStreams = [Video("h264", 1280, 720, 0), Audio()],
                    RunTimeTicks = null,
                    Files = [Stream("00001.m2ts")],
                    PlaylistName = "00001.mpls",
                    Chapters = [],
                },
                "Empty Disc (2005)" => new BlurayDiscInfo
                {
                    MediaStreams = [Video("h264", 1280, 720, 0)],
                    RunTimeTicks = TimeSpan.FromHours(1).Ticks,
                    Files = [],
                    PlaylistName = "00001.mpls",
                    Chapters = [],
                },
                _ => throw new InvalidDataException("not a disc of this suite: " + Path.GetFileName(path)),
            };
        }
    }
}
