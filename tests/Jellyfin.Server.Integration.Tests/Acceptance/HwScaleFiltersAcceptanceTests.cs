using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// The scaling the server asks of ffmpeg under each kind of hardware acceleration, for H.264 HLS
/// segments: a fixed width and height, a largest width and height, only a width, only a height,
/// only a largest width, only a largest height, a far smaller and a far larger picture than the
/// source, and a burned-in picture subtitle; of a 1080p movie, a side-by-side 3D movie, a
/// top-and-bottom 3D movie and a small movie. Recorded: the filters of each command line.
/// </summary>
/// <remarks>
/// Uses the stand-in ffmpeg of <see cref="StandInFfmpegAcceptanceTests"/>; transcodes are not run.
/// </remarks>
public sealed class HwScaleFiltersAcceptanceTests : IClassFixture<HwScaleFiltersAcceptanceTests.HwScaleFiltersFactory>
{
    private const string Suite = "HwScaleFilters";

    private static readonly string[] _hardware = ["qsv", "nvenc", "amf", "vaapi", "videotoolbox", "rkmpp", "v4l2m2m"];

    private static readonly (string Name, string Query)[] _queries =
    [
        ("fixed", "Width=1280&Height=720"),
        ("max-both", "MaxWidth=1280&MaxHeight=720"),
        ("width", "Width=1280"),
        ("height", "Height=720"),
        ("max-width", "MaxWidth=960"),
        ("max-height", "MaxHeight=480"),
        ("far-smaller", "Width=96&Height=54"),
        ("far-larger", "Width=3840&Height=2160"),
        ("burn-in", "MaxWidth=1280&MaxHeight=720&SubtitleStreamIndex=2&SubtitleMethod=Encode"),
    ];

    private readonly HwScaleFiltersFactory _factory;

    public HwScaleFiltersAcceptanceTests(HwScaleFiltersFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task HwScaleFilters_MatchRecording()
    {
        var token = TestContext.Current.CancellationToken;
        var tools = await StandInFfmpegAcceptanceTests.PrepareAsync(_factory);
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var taken = StandInFfmpegAcceptanceTests.Activate(_factory, tools);

        var items = new List<(string Name, Guid Id)>();
        foreach (var (name, width, height, threeD) in new (string, int, int, Video3DFormat?)[]
        {
            ("scale-1080p", 1920, 1080, null),
            ("scale-3d-sbs", 1920, 1080, Video3DFormat.HalfSideBySide),
            ("scale-3d-tab", 1920, 1080, Video3DFormat.FullTopAndBottom),
            ("scale-small", 320, 180, null),
        })
        {
            var id = await _factory.EnsureItemAsync(new TestItem(name, () => Streams(width, height)));
            if (threeD.HasValue && _factory.Services.GetRequiredService<ILibraryManager>().GetItemById(id) is Video video && video.Video3DFormat != threeD)
            {
                video.Video3DFormat = threeD;
                await video.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, CancellationToken.None);
            }

            items.Add((name, id));
        }

        foreach (var hardware in _hardware)
        {
            await SetHardwareAsync(client, hardware);
            var lines = new StringBuilder().Append("stand-in ffmpeg taken: ").Append(taken).Append('\n');
            foreach (var (name, id) in items)
            {
                foreach (var (label, query) in _queries)
                {
                    var session = $"scale-{hardware}-{name}-{label}";
                    using var response = await client.GetAsync(
                        new Uri($"/Videos/{id:N}/hls1/main/0.ts?MediaSourceId={id:N}&PlaySessionId={session}&VideoCodec=h264&AudioCodec=aac&SegmentContainer=ts&AllowVideoStreamCopy=false&VideoBitRate=20000000&h264-rangetype=SDR&{query}&runtimeTicks=0&actualSegmentLengthTicks=60000000", UriKind.Relative),
                        token);
                    lines.Append("== ").Append(name).Append(' ').Append(label).Append(' ').Append((int)response.StatusCode).Append('\n')
                        .Append(_factory.Transcodes.CommandLines.TryGetValue(session, out var line) ? Filters(_factory.Mask(line)) : "no ffmpeg command line").Append('\n');
                }
            }

            RecordedOutput.Verify(Suite, "hw-" + hardware, lines.ToString().TrimEnd());
        }
    }

    private static List<MediaStream> Streams(int width, int height) =>
    [
        new()
        {
            Index = 0, Type = MediaStreamType.Video, Codec = "h264", Profile = "High", Level = 41, Width = width, Height = height, BitDepth = 8,
            PixelFormat = "yuv420p", ColorTransfer = "bt709", ColorPrimaries = "bt709", ColorSpace = "bt709", RealFrameRate = 23.976f,
            AverageFrameRate = 23.976f, BitRate = 6_000_000, RefFrames = 4, IsAVC = true, IsDefault = true
        },
        new() { Index = 1, Type = MediaStreamType.Audio, Codec = "aac", Channels = 2, SampleRate = 48_000, BitRate = 192_000, Language = "eng", IsDefault = true },
        new() { Index = 2, Type = MediaStreamType.Subtitle, Codec = "PGSSUB", Language = "eng", Width = 1920, Height = 1080 },
    ];

    // The filter arguments and the hardware set-up of a command line; the rest is the same for every request.
    private static string Filters(string commandLine)
    {
        var parts = Regex.Matches(commandLine, "(-init_hw_device \\S+|-filter_hw_device \\S+|-hwaccel(?:_output_format)? \\S+|-(?:vf|filter_complex) \"[^\"]*\"|-codec:v:0 \\S+)")
            .Select(m => "  " + m.Value);
        return string.Join('\n', parts);
    }

    private static async Task SetHardwareAsync(HttpClient client, string hardware)
    {
        var token = TestContext.Current.CancellationToken;
        var options = JsonNode.Parse(await client.GetStringAsync("/System/Configuration/encoding", token))!.AsObject();
        options["HardwareAccelerationType"] = hardware;
        options["EnableHardwareEncoding"] = true;
        options["HardwareDecodingCodecs"] = new JsonArray("h264", "hevc");
        options["VaapiDevice"] = "/dev/dri/renderD128";
        options["QsvDevice"] = string.Empty;
        options["PreferSystemNativeHwDecoder"] = hardware != "nvenc";
        options["EnableSubtitleExtraction"] = true;
        using var content = new StringContent(options.ToJsonString(), Encoding.UTF8, "application/json");
        using var response = await client.PostAsync(new Uri("/System/Configuration/encoding", UriKind.Relative), content, token);
        response.EnsureSuccessStatusCode();
    }

#pragma warning disable CA1034 // Nested types should not be visible: the fixture belongs to this suite alone.
    /// <summary>
    /// The acceptance server of this suite alone, as the stand-in ffmpeg is set before it starts.
    /// </summary>
    public sealed class HwScaleFiltersFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034
}
