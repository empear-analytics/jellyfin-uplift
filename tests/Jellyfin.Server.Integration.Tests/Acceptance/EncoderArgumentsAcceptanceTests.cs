using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.MediaEncoding.Encoder;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Dlna;
using MediaBrowser.Model.Drawing;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// The arguments the media encoder gives ffprobe and ffmpeg, and how it judges an image grab:
/// probes with an analyze duration from the media source or from the configuration, a probe size,
/// a User-Agent the source requires and an RTSP source; and image grabs of a plain video, an
/// interlaced one, each 3D layout, HDR10 and Dolby Vision video with and without the tonemapx and
/// zscale filters, a seek into a Matroska file and into an MPEG-TS one, a WTV recording, each
/// chapter image resolution, an image stream into a PNG, an audio file's cover, the
/// performance trade-off with a grab that fails on key frames only, and grabs that fail, write an
/// empty file, or write the image and exit 2. Recorded: per step, how it ended (the kind of file
/// returned), and the encoder's log lines with the arguments.
/// </summary>
/// <remarks>
/// A media encoder of its own is made in process with a logger of its own, takes the stand-in
/// ffmpeg's answers about itself, and then runs the ffmpeg of <see cref="WrappedFfmpeg"/> and the
/// stand-in ffprobe. The stand-in copies "&lt;input&gt;.frame.jpg" as the grabbed image, as
/// "&lt;input&gt;.image" says.
/// </remarks>
public sealed partial class EncoderArgumentsAcceptanceTests : IClassFixture<EncoderArgumentsAcceptanceTests.EncoderArgumentsFactory>
{
    private const string Suite = "EncoderArguments";

    private readonly EncoderArgumentsFactory _factory;

    public EncoderArgumentsAcceptanceTests(EncoderArgumentsFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task EncoderArguments_MatchRecording()
    {
        var tools = await StandInFfmpegAcceptanceTests.PrepareAsync(_factory);
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        recorder.Note($"stand-in ffmpeg taken: {StandInFfmpegAcceptanceTests.Activate(_factory, tools)}");
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "encoder-arguments-" + Path.GetFileName(_factory.Root));
        Directory.CreateDirectory(root);
        var serverEncoder = _factory.Services.GetRequiredService<IMediaEncoder>();
        var config = _factory.Services.GetRequiredService<IConfiguration>();
        var serverConfig = _factory.Services.GetRequiredService<IServerConfigurationManager>();

        var logger = new CollectingLogger();
        var encoder = ActivatorUtilities.CreateInstance<MediaEncoder>(_factory.Services, (ILogger<MediaEncoder>)logger);
        recorder.Note($"own encoder took the stand-in: {encoder.SetFFmpegPath()}");
        var wrapper = WrappedFfmpeg.Write(Path.Combine(root, "wrapper"), encoder.EncoderPath);
        var exitFile = Path.Combine(root, "wrapper", "exit.txt");
        typeof(MediaEncoder).GetField("_ffmpegPath", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(encoder, wrapper);
        typeof(MediaEncoder).GetField("_ffprobePath", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(encoder, serverEncoder.ProbePath);
        var probe = serverEncoder.ProbePath;
        var temp = serverConfig.ApplicationPaths.TempDirectory;
        var allFilters = typeof(MediaEncoder).GetField("_filters", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(encoder) as List<string> ?? [];
        allFilters = [.. allFilters];

        string Video(string name, string mode)
        {
            OfflineLibraries.Write(root, name);
            OfflineLibraries.Write(root, name + ".image", mode);
            OfflineLibraries.Write(root, name + ".frame.jpg", "a frame");
            OfflineLibraries.Write(root, name + ".probe.json", """
                { "streams": [ { "index": 0, "codec_name": "h264", "codec_type": "video", "width": 1280, "height": 720 } ],
                  "format": { "format_name": "matroska,webm", "duration": "60" } }
                """);
            return Path.Combine(root, name);
        }

        static MediaSourceInfo FileSource(string path) => new() { Path = path, Protocol = MediaProtocol.File };
        static MediaStream Stream(Action<MediaStream>? set = null)
        {
            var stream = new MediaStream { Index = 0, Type = MediaStreamType.Video, Codec = "h264", Width = 1280, Height = 720 };
            set?.Invoke(stream);
            return stream;
        }

        recorder.Note("== probes");
        var probed = Video("probed.mkv", "ok");
        await StepAsync("a file", () => ProbeAsync(FileSource(probed)));
        await StepAsync("a file with an analyze duration of 3000 ms", () => ProbeAsync(new MediaSourceInfo { Path = probed, Protocol = MediaProtocol.File, AnalyzeDurationMs = 3000 }));
        config[MediaBrowser.Controller.Extensions.ConfigurationExtensions.FfmpegAnalyzeDurationKey] = "7000000";
        config[MediaBrowser.Controller.Extensions.ConfigurationExtensions.FfmpegProbeSizeKey] = "5000000";
        try
        {
            await StepAsync("a file, with analyze duration and probe size configured", () => ProbeAsync(FileSource(probed)));
            await StepAsync("a file with its own analyze duration, with both configured", () => ProbeAsync(new MediaSourceInfo { Path = probed, Protocol = MediaProtocol.File, AnalyzeDurationMs = 3000 }));
        }
        finally
        {
            config[MediaBrowser.Controller.Extensions.ConfigurationExtensions.FfmpegAnalyzeDurationKey] = null;
            config[MediaBrowser.Controller.Extensions.ConfigurationExtensions.FfmpegProbeSizeKey] = null;
        }

        await StepAsync("an HTTP source that requires a User-Agent", () => ProbeAsync(new MediaSourceInfo
        {
            Path = "http://127.0.0.1:9/stream.ts",
            Protocol = MediaProtocol.Http,
            RequiredHttpHeaders = new Dictionary<string, string> { ["User-Agent"] = "Acceptance Agent/1.0" },
        }));
        await StepAsync("an RTSP source", () => ProbeAsync(new MediaSourceInfo { Path = "rtsp://127.0.0.1:9/live", Protocol = MediaProtocol.Rtsp }));

        recorder.Note("== image grabs");
        var plain = Video("plain.mkv", "ok");
        await StepAsync("a plain video", () => GrabAsync(plain, "mkv", Stream(), null, null));
        await StepAsync("an interlaced video", () => GrabAsync(plain, "mkv", Stream(s => s.IsInterlaced = true), null, null));
        foreach (var layout in new[] { Video3DFormat.HalfSideBySide, Video3DFormat.FullSideBySide, Video3DFormat.HalfTopAndBottom, Video3DFormat.FullTopAndBottom })
        {
            await StepAsync($"3D, {layout}", () => GrabAsync(plain, "mkv", Stream(), layout, null));
        }

        var hdr10 = Stream(s =>
        {
            s.ColorTransfer = "smpte2084";
            s.ColorPrimaries = "bt2020";
        });
        var dovi = Stream(s =>
        {
            s.ColorTransfer = "smpte2084";
            s.ColorPrimaries = "bt2020";
            s.DvProfile = 5;
            s.DvBlSignalCompatibilityId = 0;
            s.RpuPresentFlag = 1;
            s.BlPresentFlag = 1;
        });
        recorder.Note($"video ranges: HDR10 stream {hdr10.VideoRange} {hdr10.VideoRangeType}, Dolby Vision stream {dovi.VideoRange} {dovi.VideoRangeType}");
        foreach (var (filters, label) in new[] { (allFilters, "with tonemapx"), (allFilters.Where(f => f != "tonemapx").ToList(), "with zscale only"), (allFilters.Where(f => f != "tonemapx" && f != "zscale").ToList(), "with neither") })
        {
            encoder.SetAvailableFilters(filters);
            await StepAsync($"HDR10, {label}", () => GrabAsync(plain, "mkv", hdr10, null, null));
            await StepAsync($"Dolby Vision, {label}", () => GrabAsync(plain, "mkv", dovi, null, null));
        }

        encoder.SetAvailableFilters(allFilters);
        await StepAsync("at 10 seconds into a Matroska file", () => GrabAsync(plain, "mkv", Stream(), null, TimeSpan.FromSeconds(10)));
        await StepAsync("at 10 seconds into an MPEG-TS file", () => GrabAsync(plain, "mpegts", Stream(), null, TimeSpan.FromSeconds(10)));
        await StepAsync("a WTV recording", () => GrabAsync(plain, "wtv", Stream(), null, null));
        var resolution = serverConfig.Configuration.ChapterImageResolution;
        try
        {
            foreach (var value in Enum.GetValues<ImageResolution>())
            {
                serverConfig.Configuration.ChapterImageResolution = value;
                await StepAsync($"chapter image resolution {value}", () => GrabAsync(plain, null, Stream(), null, null));
            }
        }
        finally
        {
            serverConfig.Configuration.ChapterImageResolution = resolution;
        }

        await StepAsync("image stream 2 into a PNG", async () => Returned(await encoder.ExtractVideoImage(plain, "mkv", FileSource(plain), Stream(s => s.Type = MediaStreamType.EmbeddedImage), 2, ImageFormat.Png, token)));
        await StepAsync("an audio file's cover", async () => Returned(await encoder.ExtractAudioImage(Video("song.flac", "ok"), 1, token)));

        config[MediaBrowser.Controller.Extensions.ConfigurationExtensions.FfmpegImgExtractPerfTradeoffKey] = "true";
        try
        {
            await StepAsync("with the performance trade-off", () => GrabAsync(plain, "mkv", Stream(), null, null));
            var keyFail = Video("key-fail.mkv", "keyfail");
            await StepAsync("with the trade-off, a grab that fails on key frames only", () => GrabAsync(keyFail, "mkv", Stream(), null, null));
        }
        finally
        {
            config[MediaBrowser.Controller.Extensions.ConfigurationExtensions.FfmpegImgExtractPerfTradeoffKey] = null;
        }

        await StepAsync("a grab that fails", () => GrabAsync(Video("failing.mkv", "fail"), "mkv", Stream(), null, null));
        await StepAsync("a grab that writes an empty file", () => GrabAsync(Video("empty.mkv", "empty"), "mkv", Stream(), null, null));
        await File.WriteAllTextAsync(exitFile, "2", token);
        await StepAsync("a grab that writes the image and exits 2", () => GrabAsync(plain, "mkv", Stream(), null, null));
        await File.WriteAllTextAsync(exitFile, "pass", token);

        recorder.Verify(Suite, "flow-encoder-arguments");

        async Task ProbeAsync(MediaSourceInfo source)
        {
            var info = await encoder.GetMediaInfo(new MediaInfoRequest { MediaSource = source, MediaType = DlnaProfileType.Video }, token);
            recorder.Note($"  probed: {info.MediaStreams.Count} streams");
        }

        async Task GrabAsync(string input, string? container, MediaStream stream, Video3DFormat? layout, TimeSpan? offset)
            => Returned(await encoder.ExtractVideoImage(input, container!, FileSource(input), stream, layout, offset, token));

        void Returned(string path)
            => recorder.Note($"  returned a {Path.GetExtension(path)} file, {(File.Exists(path) ? new FileInfo(path).Length + " bytes" : "not there")}");

        async Task StepAsync(string step, Func<Task> run)
        {
            recorder.Note($"-- {step}");
            logger.Clear();
            try
            {
                await run();
            }
            catch (Exception ex) when (ex is MediaBrowser.Common.FfmpegException or ArgumentException or IOException or System.Text.Json.JsonException or InvalidOperationException)
            {
                recorder.Note($"  threw {ex.GetType().Name}: {Show(ex.Message)}");
            }

            // Lowering ffmpeg's priority fails at random when the stand-in has already exited; the
            // encoder says so once and stops trying, so that line is left out.
            foreach (var line in logger.Lines.Where(l => !l.Contains("Unable to set process priority", StringComparison.Ordinal)))
            {
                recorder.Note("  log " + Show(line));
            }
        }

        string Show(string line)
        {
            line = line.Replace(wrapper, "<ffmpeg>", StringComparison.Ordinal).Replace(probe, "<ffprobe>", StringComparison.Ordinal);
            line = _factory.Mask(line).Replace(temp + Path.DirectorySeparatorChar, "<temp>/", StringComparison.Ordinal);
            line = NewFile().Replace(line, "<new file>.$1");
            return Threads().Replace(line, "-threads <n>");
        }
    }

    [GeneratedRegex("[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\\.(jpg|png|webp)")]
    private static partial Regex NewFile();

    [GeneratedRegex("-threads [0-9]+")]
    private static partial Regex Threads();

    private sealed class CollectingLogger : ILogger<MediaEncoder>
    {
        private ConcurrentQueue<string> _lines = new();

        public IEnumerable<string> Lines => _lines;

        public void Clear() => _lines = new();

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
            => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => _lines.Enqueue($"{logLevel}: {formatter(state, exception)}{(exception is null ? string.Empty : $" ({exception.GetType().Name})")}");
    }

#pragma warning disable CA1034 // Nested types should not be visible: the fixture belongs to this suite alone.
    /// <summary>
    /// The acceptance server of this suite alone, as it takes the stand-in for ffmpeg as its ffmpeg.
    /// </summary>
    public sealed class EncoderArgumentsFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034
}
