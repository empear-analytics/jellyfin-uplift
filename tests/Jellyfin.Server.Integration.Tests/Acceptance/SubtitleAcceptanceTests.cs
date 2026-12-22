using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Acceptance tests for subtitles over HTTP: external text subtitles converted between formats and
/// cut to a time range, graphical subtitles served as files, the HLS subtitle playlist, uploading
/// and deleting a subtitle, remote subtitle search without providers, and the fallback fonts.
/// </summary>
/// <remarks>
/// A class of its own, with a video of its own whose subtitle files are real; the video is a plain
/// <see cref="Video"/>, which no remote metadata provider handles, so the refresh after an upload
/// stays off the network. Set JELLYFIN_ACCEPTANCE_RECORD=1 to (re)record.
/// </remarks>
[TestCaseOrderer(typeof(OrdinalTestCaseOrderer))]
public sealed class SubtitleAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "Subtitles";

    private const string Srt = """
        1
        00:00:01,000 --> 00:00:03,500
        Hello, <i>world</i>.

        2
        00:00:05,000 --> 00:00:08,000
        Two lines,
        one cue.

        3
        00:01:10,250 --> 00:01:12,000
        A cue after a minute & more.

        """;

    private const string Ass = """
        [Script Info]
        ScriptType: v4.00+
        PlayResX: 1920
        PlayResY: 1080

        [V4+ Styles]
        Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding
        Style: Default,Arial,48,&H00FFFFFF,&H000000FF,&H00000000,&H00000000,0,0,0,0,100,100,0,0,1,2,0,2,10,10,10,1

        [Events]
        Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text
        Dialogue: 0,0:00:02.00,0:00:04.00,Default,,0,0,0,,{\b1}Konnichiwa{\b0}\Nsecond line
        Dialogue: 0,0:00:30.00,0:00:33.00,Default,,0,0,0,,Later

        """;

    private const string Vtt = """
        WEBVTT

        00:00:00.500 --> 00:00:02.000
        Bonjour

        00:00:20.000 --> 00:00:22.500 align:start
        <b>Au revoir</b>

        """;

    // An id no item has; Guid.Empty is refused before the item is looked up.
    private static readonly Guid _unknown = new("0badc0de-0000-4000-8000-000000000001");

    private readonly AcceptanceApplicationFactory _factory;

    public SubtitleAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Theory]
    [InlineData("srt-as-srt", 3, "srt", "")]
    [InlineData("srt-as-vtt", 3, "vtt", "")]
    [InlineData("srt-as-ass", 3, "ass", "")]
    [InlineData("srt-as-ssa", 3, "ssa", "")]
    [InlineData("srt-as-ttml", 3, "ttml", "")]
    [InlineData("srt-as-js", 3, "js", "")]
    [InlineData("srt-as-json", 3, "json", "")]
    [InlineData("srt-as-unknown", 3, "xyz", "")]
    [InlineData("srt-vtt-time-map", 3, "vtt", "?addVttTimeMap=true")]
    [InlineData("srt-vtt-range", 3, "vtt", "?startPositionTicks=40000000&endPositionTicks=750000000")]
    [InlineData("srt-vtt-range-copy-timestamps", 3, "vtt", "?startPositionTicks=40000000&endPositionTicks=750000000&copyTimestamps=true")]
    [InlineData("srt-vtt-start-only", 3, "vtt", "?startPositionTicks=600000000")]
    [InlineData("srt-legacy-index-query", 3, "vtt", "?index=5")]
    [InlineData("ass-as-ass", 4, "ass", "")]
    [InlineData("ass-as-vtt", 4, "vtt", "")]
    [InlineData("ass-as-srt", 4, "srt", "")]
    [InlineData("ass-as-ssa", 4, "ssa", "")]
    [InlineData("vtt-as-vtt", 5, "vtt", "")]
    [InlineData("vtt-as-srt", 5, "srt", "")]
    [InlineData("vtt-as-ass", 5, "ass", "")]
    [InlineData("vtt-time-map", 5, "vtt", "?addVttTimeMap=true&copyTimestamps=true")]
    [InlineData("pgs-as-sup", 6, "sup", "")]
    [InlineData("pgs-as-pgssub", 6, "pgssub", "")]
    [InlineData("pgs-as-vtt", 6, "vtt", "")]
    [InlineData("embedded-as-vtt", 2, "vtt", "")]
    [InlineData("audio-index", 1, "vtt", "")]
    [InlineData("missing-index", 99, "vtt", "")]
    public async Task GetSubtitle_MatchesRecording(string caseId, int index, string format, string query)
    {
        var video = await EnsureVideoAsync();
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        await recorder.SendAsync(HttpMethod.Get, $"/Videos/{video:D}/{video:N}/Subtitles/{index}/Stream.{format}{query}");
        recorder.Verify(Suite, caseId);
    }

    [Fact]
    public async Task SubtitleRoutes_MatchRecording()
    {
        var video = await EnsureVideoAsync();
        var bare = await EnsureVideoAsync("no-runtime", runTime: null);
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);

        await recorder.SendAsync(HttpMethod.Get, $"/Videos/{video:D}/{video:N}/Subtitles/3/600000000/Stream.vtt");
        await recorder.SendAsync(HttpMethod.Get, $"/Videos/{video:D}/{video:N}/Subtitles/3/0/Stream.srt?endPositionTicks=40000000");
        await recorder.SendAsync(HttpMethod.Get, $"/Videos/{video:D}/{video:N}/Subtitles/6/Stream.sup", range: "bytes=0-9");
        await recorder.SendAsync(HttpMethod.Get, $"/Videos/{video:D}/{video:N}/Subtitles/6/Stream.sup", range: "bytes=10-");
        await recorder.SendAsync(HttpMethod.Get, $"/Videos/{video:D}/{video:N}/Subtitles/3/subtitles.m3u8?segmentLength=10");
        await recorder.SendAsync(HttpMethod.Get, $"/Videos/{video:D}/{video:N}/Subtitles/3/subtitles.m3u8?segmentLength=30");
        await recorder.SendAsync(HttpMethod.Get, $"/Videos/{video:D}/{video:N}/Subtitles/3/subtitles.m3u8?segmentLength=0");
        await recorder.SendAsync(HttpMethod.Get, $"/Videos/{bare:D}/{bare:N}/Subtitles/3/subtitles.m3u8?segmentLength=10");
        await recorder.SendAsync(HttpMethod.Get, $"/Videos/{Guid.Empty}/{Guid.Empty:N}/Subtitles/3/subtitles.m3u8?segmentLength=10");
        await recorder.SendAsync(HttpMethod.Get, $"/Videos/{Guid.Empty}/{Guid.Empty:N}/Subtitles/3/Stream.vtt");
        await recorder.SendAsync(HttpMethod.Get, $"/Videos/{_unknown}/{_unknown:N}/Subtitles/3/subtitles.m3u8?segmentLength=10");
        await recorder.SendAsync(HttpMethod.Get, $"/Videos/{_unknown}/{_unknown:N}/Subtitles/3/Stream.vtt");
        await recorder.SendAsync(HttpMethod.Get, $"/Videos/{_unknown}/{_unknown:N}/Subtitles/6/Stream.sup");
        await recorder.SendAsync(HttpMethod.Get, $"/Videos/{video:D}/nosuchsource/Subtitles/3/Stream.vtt");

        await recorder.SendAsync(HttpMethod.Get, $"/Items/{video}/RemoteSearch/Subtitles/eng");
        await recorder.SendAsync(HttpMethod.Get, $"/Items/{video}/RemoteSearch/Subtitles/eng?isPerfectMatch=true");
        await recorder.SendAsync(HttpMethod.Get, $"/Items/{Guid.Empty}/RemoteSearch/Subtitles/eng");
        await recorder.SendAsync(HttpMethod.Get, $"/Items/{_unknown}/RemoteSearch/Subtitles/eng");
        await recorder.SendAsync(HttpMethod.Post, $"/Items/{_unknown}/RemoteSearch/Subtitles/nosuch");
        await recorder.SendAsync(HttpMethod.Post, $"/Items/{video}/RemoteSearch/Subtitles/nosuch");
        await recorder.SendAsync(HttpMethod.Post, $"/Items/{Guid.Empty}/RemoteSearch/Subtitles/nosuch");
        await recorder.SendAsync(HttpMethod.Get, "/Providers/Subtitles/Subtitles/nosuch");

        recorder.Verify(Suite, "flow-routes-and-remote-search");
    }

    [Fact]
    public async Task UploadAndDelete_MatchesRecording()
    {
        var video = await EnsureVideoAsync("upload-target");
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var folder = Path.GetDirectoryName(VideoPath("upload-target"))!;
        var streams = $"/Items/{video}?fields=MediaStreams,MediaSources";

        void NoteFiles() => recorder.Note("-- files: " + string.Join(", ", Directory.GetFiles(folder, "upload-target*").Select(Path.GetFileName).Order(StringComparer.Ordinal)));

        NoteFiles();
        await recorder.SendAsync(HttpMethod.Get, streams);
        var upload = new { Language = "ger", Format = "srt", IsForced = false, IsHearingImpaired = true, Data = Convert.ToBase64String(Encoding.UTF8.GetBytes(Srt)) };
        await _factory.WhileRefreshingAsync(() => recorder.SendAsync(HttpMethod.Post, $"/Videos/{video}/Subtitles", JsonSerializer.Serialize(upload)));
        NoteFiles();
        await recorder.SendAsync(HttpMethod.Get, streams);

        var forced = upload with { Language = "swe", Format = "vtt", IsForced = true, IsHearingImpaired = false, Data = Convert.ToBase64String(Encoding.UTF8.GetBytes(Vtt)) };
        await _factory.WhileRefreshingAsync(() => recorder.SendAsync(HttpMethod.Post, $"/Videos/{video}/Subtitles", JsonSerializer.Serialize(forced)));
        NoteFiles();
        var item = JsonNode.Parse(await recorder.SendAsync(HttpMethod.Get, streams))!;
        await recorder.SendAsync(HttpMethod.Post, $"/Videos/{Guid.Empty}/Subtitles", JsonSerializer.Serialize(upload));
        await recorder.SendAsync(HttpMethod.Post, $"/Videos/{_unknown}/Subtitles", JsonSerializer.Serialize(upload));

        var external = item["MediaStreams"]!.AsArray()
            .Where(s => s!["IsExternal"]!.GetValue<bool>() && s["Type"]!.GetValue<string>() == "Subtitle")
            .Select(s => s!["Index"]!.GetValue<int>())
            .ToList();
        foreach (var index in external.Take(1))
        {
            await recorder.SendAsync(HttpMethod.Delete, $"/Videos/{video}/Subtitles/{index}");
            NoteFiles();
            await recorder.SendAsync(HttpMethod.Get, streams);
        }

        await recorder.SendAsync(HttpMethod.Delete, $"/Videos/{video}/Subtitles/0");
        await recorder.SendAsync(HttpMethod.Delete, $"/Videos/{video}/Subtitles/99");
        await recorder.SendAsync(HttpMethod.Delete, $"/Videos/{Guid.Empty}/Subtitles/0");
        await recorder.SendAsync(HttpMethod.Delete, $"/Videos/{_unknown}/Subtitles/0");
        NoteFiles();

        recorder.Verify(Suite, "flow-upload-and-delete");
    }

    [Fact]
    public async Task FallbackFonts_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var fonts = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "subtitles-" + Path.GetFileName(_factory.Root), "fonts");
        Directory.CreateDirectory(fonts);
        await File.WriteAllTextAsync(Path.Combine(fonts, "b-font.ttf"), "not really a font, but long enough", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(fonts, "a-font.woff2"), "tiny", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(fonts, "readme.txt"), "not a font", TestContext.Current.CancellationToken);

        await recorder.SendAsync(HttpMethod.Get, "/FallbackFont/Fonts");
        await recorder.SendAsync(HttpMethod.Get, "/FallbackFont/Fonts/a-font.woff2");

        var options = JsonNode.Parse(await recorder.SendAsync(HttpMethod.Get, "/System/Configuration/encoding"))!.AsObject();
        options["FallbackFontPath"] = fonts;
        options["EnableFallbackFont"] = true;
        await recorder.SendAsync(HttpMethod.Post, "/System/Configuration/encoding", options.ToJsonString());

        await recorder.SendAsync(HttpMethod.Get, "/FallbackFont/Fonts");
        await recorder.SendAsync(HttpMethod.Get, "/FallbackFont/Fonts/a-font.woff2");
        await recorder.SendAsync(HttpMethod.Get, "/FallbackFont/Fonts/b-font.ttf");
        await recorder.SendAsync(HttpMethod.Get, "/FallbackFont/Fonts/readme.txt");
        await recorder.SendAsync(HttpMethod.Get, "/FallbackFont/Fonts/nosuch.ttf");

        options["FallbackFontPath"] = string.Empty;
        options["EnableFallbackFont"] = false;
        await recorder.SendAsync(HttpMethod.Post, "/System/Configuration/encoding", options.ToJsonString());
        await recorder.SendAsync(HttpMethod.Get, "/FallbackFont/Fonts");

        recorder.Verify(Suite, "flow-fallback-fonts");
    }

    private string VideoPath(string name)
        => Path.Combine(AcceptanceApplicationFactory.MediaFolder, "subtitles-" + Path.GetFileName(_factory.Root), name, name + ".mkv");

    /// <summary>
    /// Creates a video with real subtitle files next to it, once: an embedded subtitle (index 2),
    /// external SRT, ASS and VTT ones (3 to 5) and an external PGS one (6).
    /// </summary>
    private async Task<Guid> EnsureVideoAsync(string name = "subtitled", long? runTime = 250_000_000)
    {
        await _factory.CreateAuthenticatedClientAsync();
        var libraryManager = _factory.Services.GetRequiredService<ILibraryManager>();
        var id = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes("acceptance-subtitles/" + name)).AsSpan(0, 16));
        if (libraryManager.GetItemById(id) is not null)
        {
            return id;
        }

        var path = VideoPath(name);
        var folder = Path.GetDirectoryName(path)!;
        string Sidecar(string suffix) => Path.Combine(folder, name + suffix);
        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(path, "not really a video", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Sidecar(".eng.srt"), Srt, TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Sidecar(".jpn.ass"), Ass, TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Sidecar(".fra.vtt"), Vtt, TestContext.Current.CancellationToken);
        await File.WriteAllBytesAsync(Sidecar(".swe.sup"), Encoding.ASCII.GetBytes("PG\0\0\0\0\0\0\0\0 not a real presentation graphics stream"), TestContext.Current.CancellationToken);

        var root = libraryManager.RootFolder;
        var video = new Video
        {
            Id = id,
            Name = name,
            Path = path,
            Container = "mkv",
            RunTimeTicks = runTime,
            ParentId = root.Id,
            DateCreated = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            DateModified = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)
        };
        libraryManager.CreateItem(video, root);
        List<MediaStream> streams =
        [
            new() { Index = 0, Type = MediaStreamType.Video, Codec = "h264", Width = 1280, Height = 720, BitRate = 4_000_000, IsDefault = true },
            new() { Index = 1, Type = MediaStreamType.Audio, Codec = "aac", Channels = 2, SampleRate = 48_000, Language = "eng", IsDefault = true },
            new() { Index = 2, Type = MediaStreamType.Subtitle, Codec = "subrip", Language = "eng", Title = "Embedded" },
            new() { Index = 3, Type = MediaStreamType.Subtitle, Codec = "srt", Language = "eng", IsExternal = true, Path = Sidecar(".eng.srt") },
            new() { Index = 4, Type = MediaStreamType.Subtitle, Codec = "ass", Language = "jpn", IsExternal = true, Path = Sidecar(".jpn.ass") },
            new() { Index = 5, Type = MediaStreamType.Subtitle, Codec = "webvtt", Language = "fra", IsExternal = true, Path = Sidecar(".fra.vtt") },
            new() { Index = 6, Type = MediaStreamType.Subtitle, Codec = "PGSSUB", Language = "swe", IsExternal = true, Path = Sidecar(".swe.sup") }
        ];
        _factory.Services.GetRequiredService<IMediaStreamRepository>().SaveMediaStreams(id, streams, CancellationToken.None);
        return id;
    }
}
