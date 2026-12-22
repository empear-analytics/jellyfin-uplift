using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.MediaEncoding.Encoder;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// How the media encoder runs ffmpeg to take trickplay images on an interval: the default
/// arguments; a thread count and the quality scale at, below and above its range; a frame rate,
/// and none, with all frames and key frames only; a video whose size disagrees with its aspect ratio and one whose size agrees; key
/// frames only, and key frames only when ffmpeg fails on them; hardware acceleration of each
/// type, with and without the options that allow key frames only, with hardware encoding;
/// a stream the media source does not hold; and runs that fail, write images and exit 2, write
/// no images, or hang until the image extraction timeout. Recorded: per step, the ffmpeg command
/// the encoder logs, how it ended, the height of the stream afterwards, and whether the output
/// folder is still there and how many images it holds.
/// </summary>
/// <remarks>
/// A media encoder of its own is made in process with a logger of its own, takes the stand-in
/// ffmpeg's answers about itself, and then runs the ffmpeg of <see cref="WrappedFfmpeg"/>; the
/// stand-in writes five images unless "&lt;input&gt;.trick" says otherwise. The hanging ffmpeg
/// is a script of this suite that waits five seconds.
/// </remarks>
public sealed partial class TrickplayRunsAcceptanceTests : IClassFixture<TrickplayRunsAcceptanceTests.TrickplayRunsFactory>
{
    private const string Suite = "TrickplayRuns";

    private readonly TrickplayRunsFactory _factory;

    public TrickplayRunsAcceptanceTests(TrickplayRunsFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task TrickplayRuns_MatchRecording()
    {
        var tools = await StandInFfmpegAcceptanceTests.PrepareAsync(_factory);
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        recorder.Note($"stand-in ffmpeg taken: {StandInFfmpegAcceptanceTests.Activate(_factory, tools)}");
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "trickplay-runs-" + Path.GetFileName(_factory.Root));
        Directory.CreateDirectory(root);
        var serverConfig = _factory.Services.GetRequiredService<IServerConfigurationManager>();
        var helper = _factory.Services.GetRequiredService<EncodingHelper>();

        var logger = new CollectingLogger();
        var encoder = ActivatorUtilities.CreateInstance<MediaEncoder>(_factory.Services, (ILogger<MediaEncoder>)logger);
        recorder.Note($"own encoder took the stand-in: {encoder.SetFFmpegPath()}");
        var ffmpegField = typeof(MediaEncoder).GetField("_ffmpegPath", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var wrapper = WrappedFfmpeg.Write(Path.Combine(root, "wrapper"), encoder.EncoderPath);
        var exitFile = Path.Combine(root, "wrapper", "exit.txt");
        ffmpegField.SetValue(encoder, wrapper);
        var hanging = WriteHangingFfmpeg(Path.Combine(root, "hanging"));
        var temp = serverConfig.ApplicationPaths.TempDirectory;
        var defaultThreads = "-threads " + typeof(MediaEncoder).GetField("_threads", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(encoder) + " ";
        recorder.Note($"default thread count is 2: {defaultThreads == "-threads 2 "}");

        string Video(string name, string mode)
        {
            OfflineLibraries.Write(root, name);
            OfflineLibraries.Write(root, name + ".trick", mode);
            OfflineLibraries.Write(root, name + ".frame.jpg", "a frame");
            return Path.Combine(root, name);
        }

        var plain = Video("plain.mkv", "ok");
        var keyFail = Video("key-fail.mkv", "keyfail");
        var failing = Video("failing.mkv", "fail");
        var none = Video("none.mkv", "none");

        await StepAsync("the defaults", new Run(plain));
        await StepAsync("2 threads, quality 1", new Run(plain) { Threads = 2, Quality = 1 });
        await StepAsync("quality 0", new Run(plain) { Quality = 0 });
        await StepAsync("quality 31", new Run(plain) { Quality = 31 });
        await StepAsync("quality 40", new Run(plain) { Quality = 40 });
        await StepAsync("frame rate 23.976", new Run(plain) { Stream = s => s.AverageFrameRate = 23.976f });
        await StepAsync("no frame rate", new Run(plain) { Stream = s => s.AverageFrameRate = null });
        await StepAsync("no frame rate, key frames only", new Run(plain) { Stream = s => s.AverageFrameRate = null, KeyFramesOnly = true });
        await StepAsync("1440x1080 stored as 16:9", new Run(plain) { Stream = s => s.AspectRatio = "16:9" });
        await StepAsync("1440x1080 stored as 4:3", new Run(plain) { Stream = s => s.AspectRatio = "4:3" });
        await StepAsync("key frames only", new Run(plain) { KeyFramesOnly = true });
        await StepAsync("key frames only, failing on key frames", new Run(keyFail) { KeyFramesOnly = true });
        await StepAsync("all frames, a file that fails on key frames only", new Run(keyFail));
        await StepAsync("below normal priority", new Run(plain) { Priority = ProcessPriorityClass.BelowNormal });
        await StepAsync("a stream the media source does not hold", new Run(plain) { Foreign = true });

        var options = serverConfig.GetEncodingOptions();
        var (type, nvdec, native) = (options.HardwareAccelerationType, options.EnableEnhancedNvdecDecoder, options.PreferSystemNativeHwDecoder);
        try
        {
            foreach (var hardware in Enum.GetValues<MediaBrowser.Model.Entities.HardwareAccelerationType>())
            {
                foreach (var flags in new[] { false, true })
                {
                    options.HardwareAccelerationType = hardware;
                    options.EnableEnhancedNvdecDecoder = flags;
                    options.PreferSystemNativeHwDecoder = flags;
                    var label = $"hardware {hardware}, enhanced nvdec and native decoder {(flags ? "on" : "off")}";
                    await StepAsync($"{label}, key frames only", new Run(plain) { Hardware = true, KeyFramesOnly = true });
                    await StepAsync($"{label}, hardware encoding", new Run(plain) { Hardware = true, HardwareEncoding = true, Quality = 4 });
                }
            }
        }
        finally
        {
            (options.HardwareAccelerationType, options.EnableEnhancedNvdecDecoder, options.PreferSystemNativeHwDecoder) = (type, nvdec, native);
        }

        await StepAsync("an ffmpeg that fails", new Run(failing));
        await File.WriteAllTextAsync(exitFile, "2", token);
        await StepAsync("an ffmpeg that writes the images and exits 2", new Run(plain));
        await File.WriteAllTextAsync(exitFile, "pass", token);
        await StepAsync("an ffmpeg that writes no images", new Run(none));

        var timeout = serverConfig.Configuration.ImageExtractionTimeoutMs;
        ffmpegField.SetValue(encoder, hanging);
        serverConfig.Configuration.ImageExtractionTimeoutMs = 300;
        try
        {
            await StepAsync("an ffmpeg that hangs, with a timeout of 300 ms", new Run(plain));
        }
        finally
        {
            serverConfig.Configuration.ImageExtractionTimeoutMs = timeout;
            ffmpegField.SetValue(encoder, wrapper);
        }

        recorder.Verify(Suite, "flow-trickplay-runs");

        async Task StepAsync(string step, Run run)
        {
            recorder.Note($"-- {step}");
            logger.Clear();
            var stream = new MediaStream { Index = 1, Type = MediaStreamType.Video, Codec = "h264", Width = 1440, Height = 1080, AspectRatio = "4:3", AverageFrameRate = 25 };
            run.Stream?.Invoke(stream);
            var source = new MediaSourceInfo
            {
                Path = run.Input,
                Protocol = MediaProtocol.File,
                Container = "mkv",
                MediaStreams = [new MediaStream { Index = 0, Type = MediaStreamType.Audio, Codec = "aac" }, run.Foreign ? new MediaStream { Index = 1, Type = MediaStreamType.Video } : stream],
            };
            try
            {
                var folder = await encoder.ExtractVideoImagesOnIntervalAccelerated(
                    run.Input,
                    "mkv",
                    source,
                    stream,
                    320,
                    TimeSpan.FromSeconds(10),
                    run.Hardware,
                    run.HardwareEncoding,
                    run.Threads,
                    run.Quality,
                    run.Priority,
                    run.KeyFramesOnly,
                    helper,
                    token);
                recorder.Note($"  returned a folder in the temp folder: {Path.GetDirectoryName(folder) == temp}, {Directory.GetFiles(folder).Length} images");
                Directory.Delete(folder, true);
            }
            catch (Exception ex) when (ex is MediaBrowser.Common.FfmpegException or InvalidOperationException or ArgumentException)
            {
                recorder.Note($"  threw {ex.GetType().Name}: {Show(ex.Message)}");
            }

            recorder.Note($"  stream height afterwards: {stream.Height}");
            foreach (var line in logger.Lines.Where(l => !l.Contains("Unable to set process priority", StringComparison.Ordinal)))
            {
                recorder.Note("  log " + Show(line));
            }

            foreach (var folder in logger.Lines.Select(l => OutputFolder().Match(l)).Where(m => m.Success).Select(m => m.Groups[1].Value).Distinct())
            {
                recorder.Note($"  output folder {(Directory.Exists(folder) ? "left with " + Directory.GetFiles(folder).Length + " images" : "gone")}");
            }
        }

        string Show(string line)
        {
            line = line.Replace(wrapper, "<ffmpeg>", StringComparison.Ordinal).Replace(hanging, "<hanging ffmpeg>", StringComparison.Ordinal);
            line = _factory.Mask(line).Replace(temp + Path.DirectorySeparatorChar, "<temp>/", StringComparison.Ordinal);
            line = NewFolder().Replace(line, "<new folder>");
            return line.Replace(defaultThreads, "-threads <default> ", StringComparison.Ordinal);
        }
    }

    private static string WriteHangingFfmpeg(string folder)
    {
        Directory.CreateDirectory(folder);
        if (OperatingSystem.IsWindows())
        {
            var script = Path.Combine(folder, "ffmpeg.cmd");
            File.WriteAllText(script, "@echo off\r\nping -n 6 127.0.0.1 >nul\r\n");
            return script;
        }
        else
        {
            var script = Path.Combine(folder, "ffmpeg");
            File.WriteAllText(script, "#!/bin/sh\nsleep 5\n");
            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            return script;
        }
    }

    [GeneratedRegex("[0-9a-f]{32}")]
    private static partial Regex NewFolder();

    [GeneratedRegex("\"([^\"]+)[\\\\/]%08d\\.jpg\"")]
    private static partial Regex OutputFolder();

    private sealed record Run(string Input)
    {
        public Action<MediaStream>? Stream { get; init; }

        public int? Threads { get; init; }

        public int? Quality { get; init; }

        public ProcessPriorityClass? Priority { get; init; }

        public bool KeyFramesOnly { get; init; }

        public bool Hardware { get; init; }

        public bool HardwareEncoding { get; init; }

        public bool Foreign { get; init; }
    }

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
    public sealed class TrickplayRunsFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034
}
