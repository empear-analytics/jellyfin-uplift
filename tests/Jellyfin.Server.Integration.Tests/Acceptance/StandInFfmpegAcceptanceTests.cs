using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Model.MediaInfo;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// What the server finds out about an ffmpeg that reports a full build (version 7.0.1, every
/// decoder, encoder, filter, hardware accelerator and option the server asks for), and the
/// ffmpeg command lines it then writes for HLS segments under each kind of hardware
/// acceleration: a downscaled H.264, an HEVC and an AV1 transcode, and a burned-in subtitle,
/// of an SDR, an HDR10 and a Dolby Vision movie.
/// </summary>
/// <remarks>
/// The ffmpeg is a stand-in script, kept next to the stand-in for ffprobe of
/// <see cref="ProbedMediaAcceptanceTests"/>, that prints canned answers. Its path is in
/// encoding.xml before this suite's server starts; once started, the server is told not to skip
/// the ffmpeg check any more and to look for ffmpeg again. Transcodes are not run: the command
/// lines are those the acceptance server's transcode manager records.
/// </remarks>
public sealed class StandInFfmpegAcceptanceTests : IClassFixture<StandInFfmpegAcceptanceTests.StandInFfmpegFactory>
{
    private const string Suite = "StandInFfmpeg";

    private static readonly string[] _decoders =
    [
        "h264", "hevc", "vp8", "libvpx", "vp9", "libvpx-vp9", "av1", "libdav1d", "mpeg2video", "mpeg4", "msmpeg4", "dca", "ac3", "ac4", "aac", "mp3", "flac", "truehd",
        "h264_qsv", "hevc_qsv", "mpeg2_qsv", "vc1_qsv", "vp8_qsv", "vp9_qsv", "av1_qsv", "h264_cuvid", "hevc_cuvid", "mpeg2_cuvid", "vc1_cuvid", "mpeg4_cuvid", "vp8_cuvid",
        "vp9_cuvid", "av1_cuvid", "h264_rkmpp", "hevc_rkmpp", "mpeg1_rkmpp", "mpeg2_rkmpp", "mpeg4_rkmpp", "vp8_rkmpp", "vp9_rkmpp", "av1_rkmpp"
    ];

    private static readonly string[] _encoders =
    [
        "libx264", "libx265", "libsvtav1", "aac", "aac_at", "libfdk_aac", "ac3", "alac", "dca", "libmp3lame", "libopus", "libvorbis", "flac", "truehd", "srt",
        "h264_amf", "hevc_amf", "av1_amf", "h264_qsv", "hevc_qsv", "mjpeg_qsv", "av1_qsv", "h264_nvenc", "hevc_nvenc", "av1_nvenc", "h264_vaapi", "hevc_vaapi", "av1_vaapi",
        "mjpeg_vaapi", "h264_v4l2m2m", "h264_videotoolbox", "hevc_videotoolbox", "mjpeg_videotoolbox", "h264_rkmpp", "hevc_rkmpp", "mjpeg_rkmpp"
    ];

    private static readonly string[] _filters =
    [
        "alphasrc", "zscale", "tonemapx", "scale_qsv", "vpp_qsv", "deinterlace_qsv", "overlay_qsv", "scale_cuda", "yadif_cuda", "bwdif_cuda", "tonemap_cuda", "overlay_cuda",
        "transpose_cuda", "hwupload_cuda", "scale_opencl", "tonemap_opencl", "overlay_opencl", "transpose_opencl", "yadif_opencl", "bwdif_opencl", "scale_vaapi",
        "deinterlace_vaapi", "tonemap_vaapi", "procamp_vaapi", "overlay_vaapi", "transpose_vaapi", "hwupload_vaapi", "libplacebo", "scale_vulkan", "overlay_vulkan",
        "transpose_vulkan", "flip_vulkan", "yadif_videotoolbox", "bwdif_videotoolbox", "scale_vt", "transpose_vt", "overlay_videotoolbox", "tonemap_videotoolbox",
        "scale_rkrga", "vpp_rkrga", "overlay_rkrga"
    ];

    private static readonly string[] _hardware = ["none", "qsv", "nvenc", "amf", "vaapi", "videotoolbox", "rkmpp", "v4l2m2m"];

    private readonly StandInFfmpegFactory _factory;

    public StandInFfmpegAcceptanceTests(StandInFfmpegFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task StandInFfmpeg_MatchRecording()
    {
        var token = TestContext.Current.CancellationToken;
        var tools = await PrepareAsync(_factory);

        using var client = await _factory.CreateAuthenticatedClientAsync();
        ProbedMediaAcceptanceTests.UseStandInProbe(_factory, tools);
        var encoder = _factory.Services.GetRequiredService<IMediaEncoder>();
        var output = new StringBuilder();
        output.Append("before the check: version ").Append(encoder.EncoderVersion).Append(", h264_nvenc ").Append(encoder.SupportsEncoder("h264_nvenc")).Append('\n');

        _factory.Services.GetRequiredService<IConfiguration>()["FFmpeg:novalidation"] = "false";
        var found = encoder.SetFFmpegPath();
        output.Append("check: ").Append(found).Append(", version ").Append(encoder.EncoderVersion).Append(", pause key ").Append(encoder.IsPkeyPauseSupported)
            .Append(", VideoToolbox AV1 decode ").Append(encoder.IsVideoToolboxAv1DecodeAvailable).Append(", probe path ").Append(Path.GetFileName(encoder.ProbePath)).Append('\n');
        foreach (var name in new[] { "libx264", "h264_qsv", "h264_videotoolbox", "av1_amf", "not_an_encoder" })
        {
            output.Append("  encoder ").Append(name).Append(' ').Append(encoder.SupportsEncoder(name)).Append('\n');
        }

        foreach (var name in new[] { "hevc", "av1_cuvid", "vp9_rkmpp", "not_a_decoder" })
        {
            output.Append("  decoder ").Append(name).Append(' ').Append(encoder.SupportsDecoder(name)).Append('\n');
        }

        foreach (var name in new[] { "cuda", "qsv", "vaapi", "videotoolbox", "d3d11va", "rkmpp", "vulkan", "opencl", "drm", "not_an_accelerator" })
        {
            output.Append("  hwaccel ").Append(name).Append(' ').Append(encoder.SupportsHwaccel(name)).Append('\n');
        }

        foreach (var name in new[] { "scale_cuda", "tonemap_opencl", "scale_vt", "libplacebo", "not_a_filter" })
        {
            output.Append("  filter ").Append(name).Append(' ').Append(encoder.SupportsFilter(name)).Append('\n');
        }

        foreach (var option in Enum.GetValues<FilterOptionType>())
        {
            output.Append("  filter option ").Append(option).Append(' ').Append(encoder.SupportsFilterWithOption(option)).Append('\n');
        }

        foreach (var option in Enum.GetValues<BitStreamFilterOptionType>())
        {
            output.Append("  bitstream filter option ").Append(option).Append(' ').Append(encoder.SupportsBitStreamFilterWithOption(option)).Append('\n');
        }

        RecordedOutput.Verify(Suite, "check", output.ToString().TrimEnd());

        var items = new[] { TestItem.H264Sdr, TestItem.Hdr10, TestItem.Dovi };
        var ids = new Dictionary<string, Guid>();
        foreach (var item in items)
        {
            ids[item.Name] = await _factory.EnsureItemAsync(item);
        }

        var queries = new (string Name, string Extension, string Query)[]
        {
            ("h264-downscale", "mp4", "VideoCodec=h264&AudioCodec=aac&SegmentContainer=mp4&AllowVideoStreamCopy=false&MaxWidth=1280&VideoBitRate=3000000&h264-rangetype=SDR"),
            ("hevc", "mp4", "VideoCodec=hevc&AudioCodec=aac&SegmentContainer=mp4&AllowVideoStreamCopy=false&VideoBitRate=8000000&hevc-rangetype=SDR,HDR10"),
            ("av1", "mp4", "VideoCodec=av1&AudioCodec=opus&SegmentContainer=mp4&AllowVideoStreamCopy=false"),
            ("burn-in", "ts", "VideoCodec=h264&AudioCodec=aac&SegmentContainer=ts&SubtitleStreamIndex=2&SubtitleMethod=Encode&h264-rangetype=SDR"),
        };

        foreach (var hardware in _hardware)
        {
            await SetHardwareAsync(client, hardware);
            var lines = new StringBuilder();
            foreach (var item in items)
            {
                foreach (var (name, extension, query) in queries)
                {
                    var session = $"{hardware}-{item.Name}-{name}";
                    var id = ids[item.Name];
                    using var response = await client.GetAsync(new Uri($"/Videos/{id:N}/hls1/main/0.{extension}?MediaSourceId={id:N}&PlaySessionId={session}&{query}&runtimeTicks=0&actualSegmentLengthTicks=60000000", UriKind.Relative), token);
                    var line = _factory.Transcodes.CommandLines.TryGetValue(session, out var recorded) ? _factory.Mask(recorded) : "no ffmpeg command line";
                    lines.Append("== ").Append(item.Name).Append(' ').Append(name).Append(' ').Append((int)response.StatusCode).Append('\n').Append(line).Append('\n');
                }
            }

            RecordedOutput.Verify(Suite, "hw-" + hardware, lines.ToString().TrimEnd());
        }
    }

    private static async Task SetHardwareAsync(HttpClient client, string hardware)
    {
        var token = TestContext.Current.CancellationToken;
        var options = JsonNode.Parse(await client.GetStringAsync("/System/Configuration/encoding", token))!.AsObject();
        options["HardwareAccelerationType"] = hardware;
        options["EnableHardwareEncoding"] = true;
        options["HardwareDecodingCodecs"] = new JsonArray("h264", "hevc", "mpeg2video", "vc1", "vp8", "vp9", "av1");
        options["EnableDecodingColorDepth10Hevc"] = true;
        options["EnableDecodingColorDepth10Vp9"] = true;
        options["EnableDecodingColorDepth10HevcRext"] = true;
        options["EnableDecodingColorDepth12HevcRext"] = true;
        options["EnableTonemapping"] = true;
        options["EnableVppTonemapping"] = true;
        options["EnableVideoToolboxTonemapping"] = true;
        options["AllowHevcEncoding"] = true;
        options["AllowAv1Encoding"] = true;
        options["VaapiDevice"] = "/dev/dri/renderD128";
        options["QsvDevice"] = string.Empty;
        options["EnableIntelLowPowerH264HwEncoder"] = hardware == "qsv";
        options["EnableIntelLowPowerHevcHwEncoder"] = hardware == "qsv";
        options["PreferSystemNativeHwDecoder"] = hardware != "nvenc";
        options["EnableEnhancedNvdecDecoder"] = hardware == "nvenc";
        using var response = await client.PostAsync(new Uri("/System/Configuration/encoding", UriKind.Relative), new StringContent(options.ToJsonString(), Encoding.UTF8, "application/json"), token);
        response.EnsureSuccessStatusCode();
    }

    /// <summary>
    /// Writes the stand-in for ffmpeg and puts its path in encoding.xml; to be called before the server starts.
    /// </summary>
    /// <returns>The folder of the stand-in, where the stand-in for ffprobe belongs too.</returns>
    internal static async Task<string> PrepareAsync(AcceptanceApplicationFactory factory)
    {
        var tools = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "ffmpeg-" + Path.GetFileName(factory.Root));
        var ffmpeg = WriteStandInFfmpeg(tools);
        Directory.CreateDirectory(Path.Combine(factory.Root, "config"));
        await File.WriteAllTextAsync(Path.Combine(factory.Root, "config", "encoding.xml"), $"<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<EncodingOptions>\n  <EncoderAppPath>{ffmpeg}</EncoderAppPath>\n</EncodingOptions>\n", TestContext.Current.CancellationToken);
        return tools;
    }

    /// <summary>
    /// Makes the started server check and take the stand-in for ffmpeg, with the stand-in for ffprobe next to it.
    /// </summary>
    /// <returns>Whether the server took it.</returns>
    internal static bool Activate(AcceptanceApplicationFactory factory, string tools)
    {
        ProbedMediaAcceptanceTests.UseStandInProbe(factory, tools);
        factory.Services.GetRequiredService<IConfiguration>()["FFmpeg:novalidation"] = "false";
        return factory.Services.GetRequiredService<IMediaEncoder>().SetFFmpegPath();
    }

    /// <summary>
    /// Writes the stand-in for ffmpeg and its canned answers, and returns its path. Besides the
    /// questions of the ffmpeg check, it answers a loudness measurement (ebur128) of a file with
    /// the value in "&lt;file&gt;.lufs" next to it, if there is one, and of a list of files (concat)
    /// with -9.5 LUFS, keeping a copy of the list as "&lt;list&gt;.seen"; both answers carry a summary
    /// line before the loudness and a range line after it, as ffmpeg's do. It dumps attachments (-dump_attachment, one or more) of a file as the word in
    /// "&lt;file&gt;.dump" next to it says: "ok" writes a short text to each output, and for
    /// -dump_attachment:t writes one file for each name in "&lt;file&gt;.attachments" into the
    /// working folder; "fail" exits with an error; anything else exits without writing. It extracts or converts subtitles (-nostdin ... or -y ...) by
    /// writing a one-line subtitle of the output's format to each output, naming the stream it
    /// maps, unless "&lt;input&gt;.subs" next to the input says "fail" (it exits with an error) or
    /// "empty" (it writes empty files). It extracts images on an interval (-loglevel ... "%08d.jpg")
    /// by copying "&lt;input&gt;.frame.jpg" five times into the output folder, unless
    /// "&lt;input&gt;.trick" says "fail" (an error), "keyfail" (an error when only key frames are
    /// asked for) or "none" (no images). Any other call with an input (-i) and an absolute path as
    /// its last argument is taken as a transcode: it prints one progress line to stderr and writes
    /// "transcoded &lt;input name&gt;" to the last argument (for HLS, -hls_segment_filename, it
    /// writes four segments from -start_number, the fMP4 init file if one is named, and a playlist
    /// of them as the last argument), unless "&lt;input&gt;.transcode" says "fail" (an error) or
    /// "hold" (it then waits for a line on stdin, the "q" the server sends to stop it). A transcode
    /// to an image (.jpg, .png, .webp) copies "&lt;input&gt;.frame.jpg" to the output, unless
    /// "&lt;input&gt;.image" says "fail" (an error), "keyfail" (an error when only key frames are
    /// asked for) or "empty" (an empty file).
    /// </summary>
    private static string WriteStandInFfmpeg(string folder)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "version.txt"), """
            ffmpeg version 7.0.1-Jellyfin Copyright (c) 2000-2024 the FFmpeg developers
            built with clang version 18.1.8
            configuration: --cc=clang --pkg-config-flags=--static
            libavutil      59.  8.100 / 59.  8.100
            libavcodec     61.  3.100 / 61.  3.100
            libavformat    61.  1.100 / 61.  1.100
            libavdevice    61.  1.100 / 61.  1.100
            libavfilter    10.  1.100 / 10.  1.100
            libswscale      8.  1.100 /  8.  1.100
            libswresample   5.  1.100 /  5.  1.100
            libpostproc    58.  1.100 / 58.  1.100

            """);
        File.WriteAllText(Path.Combine(folder, "decoders.txt"), "Decoders:\n ------\n" + string.Concat(_decoders.Select(d => $" V....D {d,-20} The {d} decoder\n")));
        File.WriteAllText(Path.Combine(folder, "encoders.txt"), "Encoders:\n ------\n" + string.Concat(_encoders.Select(e => $" V....D {e,-20} The {e} encoder\n")));
        File.WriteAllText(Path.Combine(folder, "filters.txt"), "Filters:\n" + string.Concat(_filters.Select(f => $" ... {f,-20} V->V       The {f} filter\n")));
        File.WriteAllText(Path.Combine(folder, "hwaccels.txt"), "Hardware acceleration methods:\ncuda\nvaapi\nqsv\nd3d11va\nopencl\nvulkan\nvideotoolbox\nrkmpp\ndrm\n\n");
        File.WriteAllText(Path.Combine(folder, "options.txt"), "  format  GPU accelerated HDR to SDR tonemapping  bt2390  Action to take when encountering EOF from secondary input  rotate by half-turn  alpha_format  remove_dovi  remove_hdr10plus  strip\n");

        if (OperatingSystem.IsWindows())
        {
            var script = Path.Combine(folder, "ffmpeg.cmd");
            File.WriteAllText(script, string.Join("\r\n", new[]
            {
                "@echo off",
                "set \"dir=%~dp0\"",
                "if \"%~1\"==\"-version\" type \"%dir%version.txt\" & exit /b 0",
                "if \"%~1\"==\"-decoders\" type \"%dir%decoders.txt\" & exit /b 0",
                "if \"%~1\"==\"-encoders\" type \"%dir%encoders.txt\" & exit /b 0",
                "if \"%~1\"==\"-filters\" type \"%dir%filters.txt\" & exit /b 0",
                "if \"%~1\"==\"-hwaccels\" type \"%dir%hwaccels.txt\" & exit /b 0",
                "if \"%~1\"==\"-h\" goto helpcheck",
                "if \"%~1\"==\"-hide_banner\" goto hidebanner",
                ":rest",
                "if \"%~1\"==\"-loglevel\" goto trick",
                "if \"%~1\"==\"-nostdin\" goto subs",
                "if \"%~1\"==\"-y\" goto subs",
                "set \"first=%~1\"",
                "if \"%first:~0,17%\"==\"-dump_attachment:\" goto dump",
                "goto transcode",
                ":dump",
                "set \"input=\"",
                "set \"mode=\"",
                "call :dumpfind %*",
                "if not exist \"%input%.dump\" exit /b 1",
                "set /p mode=<\"%input%.dump\"",
                "if \"%mode%\"==\"fail\" exit /b 1",
                "if not \"%mode%\"==\"ok\" exit /b 0",
                "call :dumpwrite %*",
                "exit /b 0",
                ":dumpfind",
                "if \"%~1\"==\"\" exit /b 0",
                "set \"a=%~1\"",
                "if \"%a:~0,17%\"==\"-dump_attachment:\" goto dumpfindskip",
                "if \"%~1\"==\"-i\" goto dumpfound",
                "shift",
                "goto dumpfind",
                ":dumpfindskip",
                "shift",
                "shift",
                "goto dumpfind",
                ":dumpfound",
                "set input=%2",
                "set input=%input:file:=%",
                "set input=%input:\"=%",
                "exit /b 0",
                ":dumpwrite",
                "if \"%~1\"==\"\" exit /b 0",
                "set \"a=%~1\"",
                "if \"%a:~0,17%\"==\"-dump_attachment:\" goto dumpwriteone",
                "if \"%~1\"==\"-i\" exit /b 0",
                "shift",
                "goto dumpwrite",
                ":dumpwriteone",
                "set \"idx=%a:~17%\"",
                "set \"out=%~2\"",
                "shift",
                "shift",
                "if \"%idx%\"==\"t\" goto dumpwriteall",
                ">\"%out%\" echo attachment %idx%",
                "goto dumpwrite",
                ":dumpwriteall",
                "if not exist \"%input%.attachments\" goto dumpwrite",
                "for /f \"usebackq delims=\" %%N in (\"%input%.attachments\") do >\"%%N\" echo attachment %%N",
                "goto dumpwrite",
                ":transcode",
                "set \"input=\"",
                "set \"last=\"",
                "set \"segpat=\"",
                "set \"skipped=\"",
                "set \"start=0\"",
                "set \"init=\"",
                ":tcloop",
                "if \"%~1\"==\"\" goto tcdone",
                "if \"%~1\"==\"-i\" if not defined input goto tcinput",
                "if \"%~1\"==\"-hls_segment_filename\" set \"segpat=%~2\"",
                "if \"%~1\"==\"-start_number\" set \"start=%~2\"",
                "if \"%~1\"==\"-skip_frame\" set \"skipped=yes\"",
                "if \"%~1\"==\"-hls_fmp4_init_filename\" set \"init=%~2\"",
                "set \"last=%~1\"",
                "shift",
                "goto tcloop",
                ":tcinput",
                "set input=%2",
                "set input=%input:file:=%",
                "set input=%input:\"=%",
                "set \"last=%~2\"",
                "shift",
                "shift",
                "goto tcloop",
                ":tcdone",
                "if not defined input exit /b 1",
                "if not \"%last:~1,2%\"==\":\\\" exit /b 1",
                "set \"lext=%last:~-4%\"",
                "if /i \"%lext%\"==\".jpg\" goto tcimage",
                "if /i \"%lext%\"==\"jpeg\" goto tcimage",
                "if /i \"%lext%\"==\".png\" goto tcimage",
                "if /i \"%lext%\"==\"webp\" goto tcimage",
                "set \"mode=ok\"",
                "if exist \"%input%.transcode\" set /p mode=<\"%input%.transcode\"",
                "if \"%mode%\"==\"fail\" echo Conversion failed! 1>&2 & exit /b 1",
                "echo frame=  240 fps= 48 q=28.0 size=    1024kB time=00:00:10.00 bitrate= 838.9kbits/s speed=2.00x 1>&2",
                "for %%F in (\"%input%\") do set \"inname=%%~nxF\"",
                "if not defined segpat >\"%last%\" echo transcoded %inname%",
                "if not defined segpat goto tcafter",
                "for %%F in (\"%segpat%\") do (set \"segdir=%%~dpF\"& set \"segname=%%~nF\"& set \"segext=%%~xF\")",
                "set \"segbase=%segname:~0,-2%\"",
                "set /a final=start+3",
                "if not defined init goto noinit",
                "if not \"%init:~1,1%\"==\":\" set \"init=%segdir%%init%\"",
                ">\"%init%\" echo init of %inname%",
                ":noinit",
                "for /l %%N in (%start%,1,%final%) do >\"%segdir%%segbase%%%N%segext%\" echo segment %%N of %inname%",
                "(echo #EXTM3U& echo #EXT-X-VERSION:7& echo #EXT-X-TARGETDURATION:6& echo #EXT-X-MEDIA-SEQUENCE:%start%& for /l %%N in (%start%,1,%final%) do @(echo #EXTINF:6.000000,& echo %segbase%%%N%segext%))> \"%last%\"",
                ":tcafter",
                "if \"%mode%\"==\"hold\" set /p line=",
                "exit /b 0",
                ":tcimage",
                "set \"image=ok\"",
                "if exist \"%input%.image\" set /p image=<\"%input%.image\"",
                "if \"%image%\"==\"fail\" exit /b 1",
                "if \"%image%\"==\"keyfail\" if defined skipped exit /b 1",
                "if \"%image%\"==\"empty\" (type nul > \"%last%\") & exit /b 0",
                "copy /y \"%input%.frame.jpg\" \"%last%\" > nul || exit /b 1",
                "exit /b 0",
                ":trick",
                "set \"mode=ok\"",
                "set \"skip=no\"",
                "set \"input=\"",
                "set \"last=\"",
                ":trickloop",
                "if \"%~1\"==\"\" goto trickdone",
                "if \"%~1\"==\"-skip_frame\" set \"skip=yes\"",
                "if \"%~1\"==\"-i\" goto trickinput",
                "set \"last=%~1\"",
                "shift",
                "goto trickloop",
                ":trickinput",
                "set input=%2",
                "set input=%input:file:=%",
                "set input=%input:\"=%",
                "shift",
                "shift",
                "goto trickloop",
                ":trickdone",
                "if /i not \"%last:~-4%\"==\".jpg\" exit /b 0",
                "for %%F in (\"%last%\") do set \"out=%%~dpF\"",
                "if exist \"%input%.trick\" set /p mode=<\"%input%.trick\"",
                "if \"%mode%\"==\"fail\" exit /b 1",
                "if \"%mode%\"==\"keyfail\" if \"%skip%\"==\"yes\" exit /b 1",
                "if \"%mode%\"==\"none\" exit /b 0",
                "for %%N in (1 2 3 4 5) do copy /y \"%input%.frame.jpg\" \"%out%0000000%%N.jpg\" > nul",
                "exit /b 0",
                ":subs",
                "set \"mode=ok\"",
                "set \"idx=\"",
                ":subsloop",
                "if \"%~1\"==\"\" exit /b 0",
                "if \"%~1\"==\"-i\" goto subsinput",
                "if \"%~1\"==\"-map\" goto subsmap",
                "set \"arg=%~1\"",
                "if /i \"%arg:~-4%\"==\".srt\" goto subsout",
                "if /i \"%arg:~-4%\"==\".vtt\" goto subsout",
                "if /i \"%arg:~-4%\"==\".ass\" goto subsout",
                "if /i \"%arg:~-4%\"==\".ssa\" goto subsout",
                "shift",
                "goto subsloop",
                ":subsinput",
                "set input=%2",
                "set input=%input:file:=%",
                "set input=%input:\"=%",
                "if exist \"%input%.subs\" set /p mode=<\"%input%.subs\"",
                "shift",
                "shift",
                "goto subsloop",
                ":subsmap",
                "set \"idx=%~2\"",
                "set \"idx=%idx:0:=%\"",
                "shift",
                "shift",
                "goto subsloop",
                ":subsout",
                "if \"%mode%\"==\"fail\" exit /b 1",
                "if \"%mode%\"==\"empty\" (type nul > \"%arg%\") & shift & goto subsloop",
                "if /i \"%arg:~-4%\"==\".srt\" (echo 1& echo 00:00:01,000 --^> 00:00:02,500& echo Line from stream %idx%)> \"%arg%\"",
                "if /i \"%arg:~-4%\"==\".vtt\" (echo WEBVTT& echo.& echo 00:00:01.000 --^> 00:00:02.500& echo Line from stream %idx%)> \"%arg%\"",
                "if /i \"%arg:~-4%\"==\".ass\" (echo [Script Info]& echo ScriptType: v4.00+& echo.& echo [Events]& echo Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text& echo Dialogue: 0,0:00:01.00,0:00:02.50,Default,,0,0,0,,Line from stream %idx%)> \"%arg%\"",
                "if /i \"%arg:~-4%\"==\".ssa\" (echo [Script Info]& echo ScriptType: v4.00& echo.& echo [Events]& echo Format: Marked, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text& echo Dialogue: Marked=0,0:00:01.00,0:00:02.50,Default,,0,0,0,,Line from stream %idx%)> \"%arg%\"",
                "shift",
                "goto subsloop",
                ":lufs",
                "if not exist \"%~3.lufs\" exit /b 0",
                "set /p lufs=<\"%~3.lufs\"",
                "(echo [Parsed_ebur128_0 @ 0000] Summary:& echo     I:         %lufs% LUFS& echo     LRA:         1.0 LU) 1>&2",
                "exit /b 0",
                ":helpcheck",
                "if \"%~2\"==\"filter\" echo Filter %~3& type \"%dir%options.txt\" & exit /b 0",
                "if \"%~2\"==\"bsf\" echo Bit stream filter %~3& type \"%dir%options.txt\" & exit /b 0",
                "goto rest",
                ":hidebanner",
                "if \"%~2\"==\"-re\" more > nul & echo p      pause transcoding 1>&2 & exit /b 0",
                "if \"%~2\"==\"-f\" goto concat",
                "if \"%~2\"==\"-i\" goto lufs",
                "goto rest",
                ":concat",
                "copy /y \"%~7\" \"%~7.seen\" > nul",
                "(echo [Parsed_ebur128_0 @ 0000] Summary:& echo     I:         -9.5 LUFS& echo     LRA:         1.0 LU) 1>&2",
                "exit /b 0",
                string.Empty
            }));
            return script;
        }
        else
        {
            var script = Path.Combine(folder, "ffmpeg");
            File.WriteAllText(script, """
                #!/bin/sh
                dir=$(dirname "$0")
                case "$1" in
                  -version) cat "$dir/version.txt"; exit 0 ;;
                  -decoders) cat "$dir/decoders.txt"; exit 0 ;;
                  -encoders) cat "$dir/encoders.txt"; exit 0 ;;
                  -filters) cat "$dir/filters.txt"; exit 0 ;;
                  -hwaccels) cat "$dir/hwaccels.txt"; exit 0 ;;
                  -h)
                    case "$2" in
                      filter=*) echo "Filter ${2#filter=}"; cat "$dir/options.txt"; exit 0 ;;
                      bsf=*) echo "Bit stream filter ${2#bsf=}"; cat "$dir/options.txt"; exit 0 ;;
                    esac ;;
                  -hide_banner)
                    if [ "$2" = "-re" ]; then cat > /dev/null; echo "p      pause transcoding" >&2; exit 0; fi
                    if [ "$2" = "-f" ]; then cp "$7" "$7.seen"; printf '%s\n' "[Parsed_ebur128_0 @ 0x0] Summary:" "    I:         -9.5 LUFS" "    LRA:         1.0 LU" >&2; exit 0; fi
                    if [ "$2" = "-i" ]; then
                      if [ -f "$3.lufs" ]; then printf '%s\n' "[Parsed_ebur128_0 @ 0x0] Summary:" "    I:         $(cat "$3.lufs") LUFS" "    LRA:         1.0 LU" >&2; fi
                      exit 0
                    fi ;;
                  -loglevel)
                    input=""; prev=""; last=""; skip=no
                    for a in "$@"; do
                      [ "$prev" = "-i" ] && input="${a#file:}"
                      [ "$a" = "-skip_frame" ] && skip=yes
                      prev="$a"; last="$a"
                    done
                    case "$last" in
                      *.jpg)
                        out=$(dirname "$last")
                        mode=ok
                        if [ -f "$input.trick" ]; then mode=$(cat "$input.trick"); fi
                        [ "$mode" = "fail" ] && exit 1
                        [ "$mode" = "keyfail" ] && [ "$skip" = "yes" ] && exit 1
                        [ "$mode" = "none" ] && exit 0
                        for n in 1 2 3 4 5; do cp "$input.frame.jpg" "$out/0000000$n.jpg"; done ;;
                    esac
                    exit 0 ;;
                  -nostdin|-y)
                    mode=ok; idx=""; prev=""
                    for a in "$@"; do
                      if [ "$prev" = "-i" ]; then
                        input="${a#file:}"
                        if [ -f "$input.subs" ]; then mode=$(cat "$input.subs"); fi
                      elif [ "$prev" = "-map" ]; then
                        idx="${a#0:}"
                      else
                        case "$a" in
                          *.srt|*.vtt|*.ass|*.ssa)
                            [ "$mode" = "fail" ] && exit 1
                            if [ "$mode" = "empty" ]; then : > "$a"
                            else
                              case "$a" in
                                *.srt) printf '1\n00:00:01,000 --> 00:00:02,500\nLine from stream %s\n' "$idx" > "$a" ;;
                                *.vtt) printf 'WEBVTT\n\n00:00:01.000 --> 00:00:02.500\nLine from stream %s\n' "$idx" > "$a" ;;
                                *.ass) printf '[Script Info]\nScriptType: v4.00+\n\n[Events]\nFormat: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text\nDialogue: 0,0:00:01.00,0:00:02.50,Default,,0,0,0,,Line from stream %s\n' "$idx" > "$a" ;;
                                *.ssa) printf '[Script Info]\nScriptType: v4.00\n\n[Events]\nFormat: Marked, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text\nDialogue: Marked=0,0:00:01.00,0:00:02.50,Default,,0,0,0,,Line from stream %s\n' "$idx" > "$a" ;;
                              esac
                            fi ;;
                        esac
                      fi
                      prev="$a"
                    done
                    exit 0 ;;
                  -dump_attachment:*)
                    input=""; prev=""
                    for a in "$@"; do
                      [ "$prev" = "-i" ] && [ -z "$input" ] && input="${a#file:}"
                      prev="$a"
                    done
                    [ -f "$input.dump" ] || exit 1
                    mode=$(cat "$input.dump")
                    [ "$mode" = fail ] && exit 1
                    [ "$mode" = ok ] || exit 0
                    while [ $# -gt 1 ]; do
                      case "$1" in
                        -dump_attachment:t)
                          if [ -f "$input.attachments" ]; then
                            while IFS= read -r name; do [ -n "$name" ] && echo "attachment $name" > "$name"; done < "$input.attachments"
                          fi
                          shift 2 ;;
                        -dump_attachment:*) echo "attachment ${1#-dump_attachment:}" > "$2"; shift 2 ;;
                        -i) break ;;
                        *) shift ;;
                      esac
                    done
                    exit 0 ;;
                esac
                input=""; prev=""; last=""; segpat=""; start=0; init=""
                for a in "$@"; do
                  if [ "$prev" = "-i" ] && [ -z "$input" ]; then input="${a#file:}"; fi
                  [ "$prev" = "-hls_segment_filename" ] && segpat="$a"
                  [ "$prev" = "-start_number" ] && start="$a"
                  [ "$prev" = "-hls_fmp4_init_filename" ] && init="$a"
                  prev="$a"; last="$a"
                done
                [ -n "$input" ] || exit 1
                case "$last" in /*) ;; *) exit 1 ;; esac
                case "$last" in
                  *.jpg|*.jpeg|*.png|*.webp)
                    image=ok
                    if [ -f "$input.image" ]; then image=$(cat "$input.image"); fi
                    skipped=no
                    for a in "$@"; do [ "$a" = "-skip_frame" ] && skipped=yes; done
                    [ "$image" = "fail" ] && exit 1
                    [ "$image" = "keyfail" ] && [ "$skipped" = "yes" ] && exit 1
                    if [ "$image" = "empty" ]; then : > "$last"; exit 0; fi
                    cp "$input.frame.jpg" "$last" || exit 1
                    exit 0 ;;
                esac
                mode=ok
                if [ -f "$input.transcode" ]; then mode=$(cat "$input.transcode"); fi
                if [ "$mode" = "fail" ]; then echo "Conversion failed!" >&2; exit 1; fi
                echo "frame=  240 fps= 48 q=28.0 size=    1024kB time=00:00:10.00 bitrate= 838.9kbits/s speed=2.00x" >&2
                if [ -n "$segpat" ]; then
                  segdir=$(dirname "$segpat")
                  if [ -n "$init" ]; then
                    case "$init" in /*) ;; *) init="$segdir/$init" ;; esac
                    echo "init of ${input##*/}" > "$init"
                  fi
                  list="#EXTM3U\n#EXT-X-VERSION:7\n#EXT-X-TARGETDURATION:6\n#EXT-X-MEDIA-SEQUENCE:$start\n"
                  n=$start
                  while [ "$n" -lt $((start + 4)) ]; do
                    segment="${segpat%%\%d*}$n${segpat#*%d}"
                    echo "segment $n of ${input##*/}" > "$segment"
                    list="$list#EXTINF:6.000000,\n${segment##*/}\n"
                    n=$((n + 1))
                  done
                  printf "$list" > "$last"
                else
                  printf 'transcoded %s\n' "${input##*/}" > "$last"
                fi
                if [ "$mode" = "hold" ]; then read line; fi
                exit 0

                """);
            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            return script;
        }
    }

#pragma warning disable CA1034 // Nested types should not be visible: the fixture belongs to this suite alone.
    /// <summary>
    /// The acceptance server of this suite alone, as it takes the stand-in for ffmpeg as its ffmpeg.
    /// </summary>
    public sealed class StandInFfmpegFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034
}
