using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.IO;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.MediaEncoding.Attachments;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.MediaInfo;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// How the attachment extractor runs ffmpeg and judges its exit: all attachments of a media source
/// at once (names that are plain file names) and one by one (a name that is a path), for a source
/// with a video stream and one with only subtitles (as a .mks), with ffmpeg exiting 0, 1 or 2,
/// writing the files or not; a second request with every file there and one with a file missing;
/// a source whose id is not a GUID; a concat list as input; and single attachments of a scanned
/// movie as the attachment endpoint asks for them. Recorded: per step, how it ended, the
/// extractor's log lines (with the ffmpeg arguments) and the files in the attachment folder.
/// </summary>
/// <remarks>
/// The extractor is made in process with a logger of its own and an ffmpeg that is a wrapper
/// around the stand-in of <see cref="StandInFfmpegAcceptanceTests"/>: the wrapper runs the
/// stand-in (which dumps attachments as "&lt;input&gt;.dump" says) and then exits with the code in
/// its exit.txt, or with the stand-in's when that says "pass".
/// </remarks>
public sealed class AttachmentRunsAcceptanceTests : IClassFixture<AttachmentRunsAcceptanceTests.AttachmentRunsFactory>
{
    private const string Suite = "AttachmentRuns";

    private readonly AttachmentRunsFactory _factory;

    public AttachmentRunsAcceptanceTests(AttachmentRunsFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task AttachmentRuns_MatchRecording()
    {
        var tools = await StandInFfmpegAcceptanceTests.PrepareAsync(_factory);
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        recorder.Note($"stand-in ffmpeg taken: {StandInFfmpegAcceptanceTests.Activate(_factory, tools)}");
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "attachment-runs-" + Path.GetFileName(_factory.Root));
        Directory.CreateDirectory(root);
        var encoder = _factory.Services.GetRequiredService<IMediaEncoder>();
        var pathManager = _factory.Services.GetRequiredService<IPathManager>();
        var libraryManager = _factory.Services.GetRequiredService<ILibraryManager>();

        var wrapper = WriteWrapper(Path.Combine(root, "wrapper"), encoder.EncoderPath);
        var exitFile = Path.Combine(root, "wrapper", "exit.txt");
        var proxy = DispatchProxy.Create<IMediaEncoder, EncoderProxy>();
        ((EncoderProxy)(object)proxy).Inner = encoder;
        ((EncoderProxy)(object)proxy).Path = wrapper;
        var logger = new CollectingLogger();
        string? movieFolder = null;
        using var extractor = new AttachmentExtractor(
            logger,
            _factory.Services.GetRequiredService<IFileSystem>(),
            proxy,
            _factory.Services.GetRequiredService<IMediaSourceManager>(),
            pathManager);

        // A scanned movie for the single attachments, as the attachment endpoint asks for them.
        var movie = Path.Combine(root, "library", "Fonts (2020)", "Fonts (2020).mkv");
        OfflineLibraries.Write(root, "library/Fonts (2020)/Fonts (2020).mkv");
        OfflineLibraries.Write(root, "library/Fonts (2020)/Fonts (2020).mkv.dump", "ok");
        OfflineLibraries.Write(root, "library/Fonts (2020)/Fonts (2020).mkv.probe.json", """
            { "streams": [
              { "index": 0, "codec_name": "h264", "codec_type": "video", "width": 1280, "height": 720 },
              { "index": 1, "codec_name": "ttf", "codec_type": "attachment", "tags": { "filename": "first.ttf", "mimetype": "font/ttf" } },
              { "index": 2, "codec_name": "ttf", "codec_type": "attachment", "tags": { "filename": "second.ttf", "mimetype": "font/ttf" } },
              { "index": 3, "codec_name": "ttf", "codec_type": "attachment", "tags": { "filename": "third.ttf", "mimetype": "font/ttf" } } ],
              "format": { "format_name": "matroska,webm", "duration": "60" } }
            """);
        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Attachment Run Movies", "movies", Path.Combine(root, "library"));
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        static MediaStream[] VideoStreams() => [new MediaStream { Index = 0, Type = MediaStreamType.Video, Codec = "h264" }];
        static MediaStream[] SubtitleStreams() => [new MediaStream { Index = 0, Type = MediaStreamType.Subtitle, Codec = "ass" }];
        static MediaAttachment Font(int index, string? name) => new() { Index = index, Codec = "ttf", FileName = name, MimeType = "font/ttf" };
        static MediaAttachment Cover(int index) => new() { Index = index, Codec = "mjpeg", FileName = "cover.jpg", MimeType = "image/jpeg" };

        MediaSourceInfo Source(string id, string file, string dump, MediaStream[] streams, params MediaAttachment[] attachments)
        {
            var path = Path.Combine(root, file);
            OfflineLibraries.Write(root, file);
            OfflineLibraries.Write(root, file + ".dump", dump);
            OfflineLibraries.Write(root, file + ".attachments", string.Join("\n", attachments.Where(a => a.Codec != "mjpeg").Select(a => a.FileName)) + "\n");
            return new MediaSourceInfo { Id = id, Path = path, Protocol = MediaProtocol.File, MediaStreams = streams, MediaAttachments = attachments };
        }

        recorder.Note("== all at once (plain file names)");
        var atOnce = Source("0a000000000000000000000000000001", "at-once.mkv", "ok", VideoStreams(), Font(1, "a.ttf"), Font(2, "b.ttf"), Cover(3));
        await StepAsync("video, ffmpeg writes them and exits 0", atOnce, "pass", () => extractor.ExtractAllAttachments(atOnce.Path, atOnce, token));
        await StepAsync("the same again, every file there", atOnce, "pass", () => extractor.ExtractAllAttachments(atOnce.Path, atOnce, token));
        File.Delete(Path.Combine(pathManager.GetAttachmentFolderPath(atOnce.Id)!, "b.ttf"));
        await StepAsync("the same with b.ttf removed", atOnce, "pass", () => extractor.ExtractAllAttachments(atOnce.Path, atOnce, token));

        var mks = Source("0a000000000000000000000000000002", "subs-only.mks", "ok", SubtitleStreams(), Font(1, "c.ttf"));
        await StepAsync("subtitles only (.mks), ffmpeg writes and exits 1", mks, "1", () => extractor.ExtractAllAttachments(mks.Path, mks, token));
        var mksTwo = Source("0a000000000000000000000000000003", "subs-only-2.mks", "ok", SubtitleStreams(), Font(1, "d.ttf"));
        await StepAsync("subtitles only (.mks), ffmpeg writes and exits 2", mksTwo, "2", () => extractor.ExtractAllAttachments(mksTwo.Path, mksTwo, token));
        var videoOne = Source("0a000000000000000000000000000004", "video-exit-1.mkv", "ok", VideoStreams(), Font(1, "e.ttf"));
        await StepAsync("video, ffmpeg writes and exits 1", videoOne, "1", () => extractor.ExtractAllAttachments(videoOne.Path, videoOne, token));
        var silent = Source("0a000000000000000000000000000005", "silent.mkv", "nothing", VideoStreams(), Font(1, "f.ttf"));
        await StepAsync("video, ffmpeg writes nothing and exits 0", silent, "pass", () => extractor.ExtractAllAttachments(silent.Path, silent, token));
        var concat = Source("0a000000000000000000000000000006", "list.concat", "ok", VideoStreams(), Font(1, "g.ttf"));
        await StepAsync("a concat list as input", concat, "pass", () => extractor.ExtractAllAttachments(concat.Path, concat, token));
        var notGuid = Source("live-stream-1", "live.mkv", "ok", VideoStreams(), Font(1, "h.ttf"));
        await StepAsync("a source whose id is not a GUID", notGuid, "pass", () => extractor.ExtractAllAttachments(notGuid.Path, notGuid, token));

        recorder.Note("== one by one (a name that is a path)");
        var oneByOne = Source("0b000000000000000000000000000001", "one-by-one.mkv", "ok", VideoStreams(), Font(1, "fonts/a.ttf"), Font(2, "b.ttf"), Cover(3));
        await StepAsync("video, ffmpeg writes them and exits 0", oneByOne, "pass", () => extractor.ExtractAllAttachments(oneByOne.Path, oneByOne, token));
        await StepAsync("the same again, every file there", oneByOne, "pass", () => extractor.ExtractAllAttachments(oneByOne.Path, oneByOne, token));
        var oneMks = Source("0b000000000000000000000000000002", "one-subs.mkv", "ok", SubtitleStreams(), Font(1, "fonts/c.ttf"));
        await StepAsync("subtitles only, ffmpeg writes and exits 1", oneMks, "1", () => extractor.ExtractAllAttachments(oneMks.Path, oneMks, token));
        var oneTwo = Source("0b000000000000000000000000000003", "one-exit-2.mkv", "ok", VideoStreams(), Font(1, "fonts/d.ttf"), Font(2, "e.ttf"));
        await StepAsync("video, ffmpeg writes and exits 2", oneTwo, "2", () => extractor.ExtractAllAttachments(oneTwo.Path, oneTwo, token));
        var oneSilent = Source("0b000000000000000000000000000004", "one-silent.mkv", "nothing", VideoStreams(), Font(1, "fonts/f.ttf"));
        await StepAsync("video, ffmpeg writes nothing and exits 0", oneSilent, "pass", () => extractor.ExtractAllAttachments(oneSilent.Path, oneSilent, token));
        var oneNotGuid = Source("live-stream-2", "one-live.mkv", "ok", VideoStreams(), Font(1, "fonts/h.ttf"));
        await StepAsync("a source whose id is not a GUID", oneNotGuid, "pass", () => extractor.ExtractAllAttachments(oneNotGuid.Path, oneNotGuid, token));

        recorder.Note("== single attachments of a scanned movie");
        var item = libraryManager.GetItemList(new InternalItemsQuery { Path = movie }).Single();
        var itemSource = new MediaSourceInfo { Id = item.Id.ToString("N"), Path = movie };

        // The scanned movie's id differs on each run, and so does its attachment folder.
        movieFolder = pathManager.GetAttachmentFolderPath(itemSource.Id);
        await StepAsync("first.ttf, ffmpeg writes it and exits 0", itemSource, "pass", () => ReadAsync(item, 1));
        await StepAsync("first.ttf again, from the cache", itemSource, "pass", () => ReadAsync(item, 1));
        await StepAsync("second.ttf, ffmpeg writes it and exits 2", itemSource, "2", () => ReadAsync(item, 2));
        await File.WriteAllTextAsync(movie + ".dump", "nothing", token);
        await StepAsync("third.ttf, ffmpeg writes nothing and exits 0", itemSource, "pass", () => ReadAsync(item, 3));

        recorder.Verify(Suite, "flow-attachment-runs");

        async Task ReadAsync(BaseItem video, int index)
        {
            var (attachment, stream) = await extractor.GetAttachment(video, video.Id.ToString("N"), index, token);
            await using (stream)
            {
                using var reader = new StreamReader(stream);
                recorder.Note($"  served {attachment.FileName}: \"{(await reader.ReadToEndAsync(token)).Trim()}\"");
            }
        }

        async Task StepAsync(string step, MediaSourceInfo source, string exit, Func<Task> run)
        {
            recorder.Note($"-- {step}");
            await File.WriteAllTextAsync(exitFile, exit, token);
            logger.Clear();
            try
            {
                await run();
                recorder.Note("  ended");
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException)
            {
                recorder.Note($"  threw {ex.GetType().Name}: {Show(ex.Message)}");
            }

            foreach (var line in logger.Lines)
            {
                recorder.Note("  log " + Show(line));
            }

            var folder = pathManager.GetAttachmentFolderPath(source.Id);
            var files = folder is null ? "no folder for this id" : !Directory.Exists(folder) ? "no folder" : string.Join(", ", Directory.EnumerateFiles(folder).Select(Path.GetFileName).Order(StringComparer.Ordinal));
            recorder.Note($"  attachment folder: {(files.Length == 0 ? "empty" : files)}");
        }

        string Show(string text)
        {
            text = text.Replace(wrapper, "<ffmpeg>", StringComparison.Ordinal);
            if (movieFolder is not null)
            {
                text = text.Replace(movieFolder, "<the movie's attachment folder>", StringComparison.Ordinal);
            }

            return _factory.Mask(text);
        }
    }

    private static string WriteWrapper(string folder, string standIn)
    {
        Directory.CreateDirectory(folder);
        if (OperatingSystem.IsWindows())
        {
            var script = Path.Combine(folder, "ffmpeg.cmd");
            File.WriteAllText(script, string.Join("\r\n", new[]
            {
                "@echo off",
                $"call \"{standIn}\" %*",
                "set code=%errorlevel%",
                "set /p override=<\"%~dp0exit.txt\"",
                "if not \"%override%\"==\"pass\" exit /b %override%",
                "exit /b %code%",
            }) + "\r\n");
            return script;
        }
        else
        {
            var script = Path.Combine(folder, "ffmpeg");
            File.WriteAllText(script, string.Join("\n", new[]
            {
                "#!/bin/sh",
                $"\"{standIn}\" \"$@\"",
                "code=$?",
                "read override < \"$(dirname \"$0\")/exit.txt\"",
                "if [ \"$override\" != \"pass\" ]; then exit \"$override\"; fi",
                "exit $code",
            }) + "\n");
            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            return script;
        }
    }

    private sealed class CollectingLogger : ILogger<AttachmentExtractor>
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
    /// Passes every call on to the server's media encoder, but names the wrapper as its ffmpeg.
    /// </summary>
    public class EncoderProxy : DispatchProxy
    {
        internal IMediaEncoder? Inner { get; set; }

        internal string? Path { get; set; }

        /// <inheritdoc />
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            ArgumentNullException.ThrowIfNull(targetMethod);
            if (targetMethod.Name == "get_" + nameof(IMediaEncoder.EncoderPath))
            {
                return Path;
            }

            try
            {
                return targetMethod.Invoke(Inner, args);
            }
            catch (TargetInvocationException e) when (e.InnerException is not null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw();
                throw;
            }
        }
    }

    /// <summary>
    /// The acceptance server of this suite alone, as it takes the stand-in for ffmpeg as its ffmpeg.
    /// </summary>
    public sealed class AttachmentRunsFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034
}
