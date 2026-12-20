using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.IO;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.MediaEncoding.Subtitles;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.MediaInfo;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// How the subtitle encoder runs ffmpeg and reads subtitle files: the embedded subtitle streams of
/// a media source extracted at once (subrip, ass and mov_text; VobSub and PGS; a stream in an
/// external .mks, alone and beside an embedded one), again from the cache, and with ffmpeg writing empty files, failing with a
/// message, or writing the files and exiting 2; the character set of external files (UTF-8,
/// Latin-1, UTF-16 .ass); and external subtitles of a video as the subtitle endpoint asks
/// for them (as they are, re-encoded from Latin-1, converted to WebVTT, and SAMI files that ffmpeg
/// converts), and a request without a media source id. Recorded: per step, how it ended, the
/// encoder's log lines (with the ffmpeg arguments), the cached files, and what was served.
/// </summary>
/// <remarks>
/// The encoder is made in process with a logger of its own and the ffmpeg of
/// <see cref="WrappedFfmpeg"/>: the stand-in, which writes one line for each subtitle output of
/// .srt, .vtt, .ass or .ssa (and nothing for other outputs), as "&lt;input&gt;.subs" says.
/// </remarks>
public sealed class SubtitleRunsAcceptanceTests : IClassFixture<SubtitleRunsAcceptanceTests.SubtitleRunsFactory>
{
    private const string Suite = "SubtitleRuns";

    private const string French = "Le café était très bon, à côté de la fenêtre. Où êtes-vous allé? Déjà vu, garçon, élève, août, Noël.";

    private readonly SubtitleRunsFactory _factory;

    public SubtitleRunsAcceptanceTests(SubtitleRunsFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task SubtitleRuns_MatchRecording()
    {
        var tools = await StandInFfmpegAcceptanceTests.PrepareAsync(_factory);
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        recorder.Note($"stand-in ffmpeg taken: {StandInFfmpegAcceptanceTests.Activate(_factory, tools)}");
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "subtitle-runs-" + Path.GetFileName(_factory.Root));
        Directory.CreateDirectory(root);
        var encoder = _factory.Services.GetRequiredService<IMediaEncoder>();
        var pathManager = _factory.Services.GetRequiredService<IPathManager>();
        var libraryManager = _factory.Services.GetRequiredService<ILibraryManager>();
        var mediaSourceManager = _factory.Services.GetRequiredService<IMediaSourceManager>();

        var wrapper = WrappedFfmpeg.Write(Path.Combine(root, "wrapper"), encoder.EncoderPath);
        var exitFile = Path.Combine(root, "wrapper", "exit.txt");
        var stderrFile = Path.Combine(root, "wrapper", "stderr.txt");
        var logger = new CollectingLogger();
        using var subtitles = new SubtitleEncoder(
            logger,
            _factory.Services.GetRequiredService<IFileSystem>(),
            WrappedFfmpeg.Encoder(encoder, wrapper),
            _factory.Services.GetRequiredService<IHttpClientFactory>(),
            mediaSourceManager,
            _factory.Services.GetRequiredService<ISubtitleParser>(),
            pathManager,
            _factory.Services.GetRequiredService<IServerConfigurationManager>());
        ISubtitleEncoder asInterface = subtitles;
        string? movieId = null;

        // A video with external subtitles, made in process as in SubtitleFormats, for the subtitle endpoint's way in.
        var movieFolder = Path.Combine(root, "movie");
        Directory.CreateDirectory(movieFolder);
        var moviePath = Path.Combine(movieFolder, "subs.mkv");
        await File.WriteAllTextAsync(moviePath, "not really a video", token);
        var externals = new (string File, Func<Task> Write)[]
        {
            ("subs.en.srt", () => File.WriteAllTextAsync(Path.Combine(movieFolder, "subs.en.srt"), Srt("Plain text, naïve café"), new UTF8Encoding(false), token)),
            ("subs.fr.srt", () => File.WriteAllBytesAsync(Path.Combine(movieFolder, "subs.fr.srt"), Encoding.Latin1.GetBytes(Srt(French)), token)),
            ("subs.ja.sami", () => File.WriteAllTextAsync(Path.Combine(movieFolder, "subs.ja.sami"), Sami("UTF-16 SAMI line"), Encoding.Unicode, token)),
            ("subs.de.sami", () => File.WriteAllBytesAsync(Path.Combine(movieFolder, "subs.de.sami"), Encoding.Latin1.GetBytes(Sami(French)), token)),
        };
        List<MediaStream> movieStreams = [new() { Index = 0, Type = MediaStreamType.Video, Codec = "h264", Width = 1280, Height = 720, IsDefault = true }];
        for (var i = 0; i < externals.Length; i++)
        {
            await externals[i].Write();
            var file = Path.Combine(movieFolder, externals[i].File);
            movieStreams.Add(new() { Index = i + 1, Type = MediaStreamType.Subtitle, Codec = Path.GetExtension(file).TrimStart('.'), Language = "fre", IsExternal = true, Path = file, SupportsExternalStream = true });
        }

        var item = new Video
        {
            Id = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes("acceptance-subtitle-runs")).AsSpan(0, 16)),
            Name = "subs",
            Path = moviePath,
            Container = "mkv",
            RunTimeTicks = 100_000_000,
            ParentId = libraryManager.RootFolder.Id,
            DateCreated = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            DateModified = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
        };
        libraryManager.CreateItem(item, libraryManager.RootFolder);
        _factory.Services.GetRequiredService<IMediaStreamRepository>().SaveMediaStreams(item.Id, movieStreams, CancellationToken.None);

        static MediaStream Video() => new() { Index = 0, Type = MediaStreamType.Video, Codec = "h264" };
        static MediaStream Sub(int index, string codec, string? path = null)
            => new() { Index = index, Type = MediaStreamType.Subtitle, Codec = codec, SupportsExternalStream = true, IsExternal = path is not null, Path = path! };

        MediaSourceInfo Source(string id, string file, string mode, params MediaStream[] streams)
        {
            var path = Path.Combine(root, file);
            OfflineLibraries.Write(root, file);
            OfflineLibraries.Write(root, file + ".subs", mode);
            return new MediaSourceInfo { Id = id, Path = path, Protocol = MediaProtocol.File, MediaStreams = [Video(), .. streams] };
        }

        recorder.Note("== embedded streams extracted at once");
        var text = Source("5a000000000000000000000000000001", "text.mkv", "ok", Sub(1, "subrip"), Sub(2, "ass"), Sub(3, "mov_text"));
        await StepAsync("subrip, ass and mov_text, ffmpeg writes them", text, () => subtitles.ExtractAllExtractableSubtitles(text, token));
        await StepAsync("the same again, from the cache", text, () => subtitles.ExtractAllExtractableSubtitles(text, token));
        var empty = Source("5a000000000000000000000000000002", "empty.mkv", "empty", Sub(1, "subrip"), Sub(2, "ass"));
        await StepAsync("ffmpeg writes empty files", empty, () => subtitles.ExtractAllExtractableSubtitles(empty, token));
        var failing = Source("5a000000000000000000000000000003", "failing.mkv", "fail", Sub(1, "subrip"));
        await File.WriteAllTextAsync(stderrFile, "Invalid data found when processing input", token);
        await StepAsync("ffmpeg fails and says why", failing, () => subtitles.ExtractAllExtractableSubtitles(failing, token));
        File.Delete(stderrFile);
        var exitTwo = Source("5a000000000000000000000000000004", "exit-two.mkv", "ok", Sub(1, "subrip"));
        await File.WriteAllTextAsync(exitFile, "2", token);
        await StepAsync("ffmpeg writes the file and exits 2", exitTwo, () => subtitles.ExtractAllExtractableSubtitles(exitTwo, token));
        await File.WriteAllTextAsync(exitFile, "pass", token);
        var images = Source("5a000000000000000000000000000005", "images.mkv", "ok", Sub(1, "dvd_subtitle"), Sub(2, "pgssub"));
        await StepAsync("VobSub and PGS (outputs the stand-in does not write)", images, () => subtitles.ExtractAllExtractableSubtitles(images, token));
        OfflineLibraries.Write(root, "external.mks");
        OfflineLibraries.Write(root, "external.mks.subs", "ok");
        var mksOnly = Source("5a000000000000000000000000000006", "mks-only.mkv", "ok", Sub(1, "subrip", Path.Combine(root, "external.mks")), Sub(2, "ass", Path.Combine(root, "external.mks")));
        await StepAsync("two streams in an external .mks", mksOnly, () => subtitles.ExtractAllExtractableSubtitles(mksOnly, token));
        var external = Source("5a000000000000000000000000000007", "with-mks.mkv", "ok", Sub(1, "subrip"), Sub(2, "subrip", Path.Combine(root, "external.mks")));
        await StepAsync("one embedded stream and one in an external .mks", external, () => subtitles.ExtractAllExtractableSubtitles(external, token));

        recorder.Note("== character sets of external files");
        var charsets = new MediaSourceInfo { Id = "5b000000000000000000000000000001", Path = Path.Combine(root, "charsets.mkv"), MediaStreams = [Video()] };
        await File.WriteAllTextAsync(Path.Combine(root, "utf8.srt"), Srt("Plain text, naïve café"), new UTF8Encoding(false), token);
        await File.WriteAllBytesAsync(Path.Combine(root, "latin1.srt"), Encoding.Latin1.GetBytes(Srt(French)), token);
        await File.WriteAllTextAsync(Path.Combine(root, "utf16.ass"), Ass(French), Encoding.Unicode, token);
        await File.WriteAllTextAsync(Path.Combine(root, "utf16.srt"), Srt(French), Encoding.Unicode, token);
        foreach (var file in new[] { "utf8.srt", "latin1.srt", "utf16.ass", "utf16.srt" })
        {
            var stream = Sub(9, Path.GetExtension(file).TrimStart('.'), Path.Combine(root, file));
            await StepAsync(file, charsets, async () => recorder.Note($"  character set: \"{await subtitles.GetSubtitleFileCharacterSet(stream, "fre", charsets, token)}\""));
        }

        recorder.Note("== external subtitles of a video");
        movieId = item.Id.ToString("N");
        int IndexOf(string file) => movieStreams.Single(s => s.Path is not null && Path.GetFileName(s.Path) == file).Index;
        var movieSource = new MediaSourceInfo { Id = movieId };
        await StepAsync("the UTF-8 .srt as srt", movieSource, () => ServeAsync(item, IndexOf("subs.en.srt"), "srt"));
        await StepAsync("the Latin-1 .srt as srt", movieSource, () => ServeAsync(item, IndexOf("subs.fr.srt"), "srt"));
        await StepAsync("the UTF-8 .srt as vtt", movieSource, () => ServeAsync(item, IndexOf("subs.en.srt"), "vtt"));
        await StepAsync("the UTF-16 .sami as srt", movieSource, () => ServeAsync(item, IndexOf("subs.ja.sami"), "srt"));
        await StepAsync("the Latin-1 .sami as srt", movieSource, () => ServeAsync(item, IndexOf("subs.de.sami"), "srt"));
        await StepAsync("without a media source id", movieSource, () => asInterface.GetSubtitles(item, " ", IndexOf("subs.en.srt"), "srt", 0, 0, false, token));

        recorder.Verify(Suite, "flow-subtitle-runs");

        async Task ServeAsync(BaseItem video, int index, string format)
        {
            var stream = await asInterface.GetSubtitles(video, video.Id.ToString("N"), index, format, 0, 0, false, token);
            await using (stream)
            {
                var buffer = stream is MemoryStream memory && memory.TryGetBuffer(out _) ? "its buffer can be had" : "no buffer to be had";
                recorder.Note($"  served a {(stream is MemoryStream ? "memory stream" : "file stream")}, writable {stream.CanWrite}, {buffer}");
                using var reader = new StreamReader(stream);
                var body = await reader.ReadToEndAsync(token);
                recorder.Note("  body: " + string.Join(" | ", body.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Take(6)));
            }
        }

        async Task StepAsync(string step, MediaSourceInfo mediaSource, Func<Task> run)
        {
            recorder.Note($"-- {step}");
            logger.Clear();
            try
            {
                await run();
                recorder.Note("  ended");
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException or MediaBrowser.Common.FfmpegException)
            {
                recorder.Note($"  threw {ex.GetType().Name}: {Show(ex.Message)}");
            }

            foreach (var line in logger.Lines)
            {
                recorder.Note("  log " + Show(line));
            }

            var folder = pathManager.GetSubtitleFolderPath(mediaSource.Id);
            var files = folder is null || !Directory.Exists(folder) ? "no folder" : string.Join(", ", Directory.EnumerateFiles(folder).Select(f => $"{Path.GetFileName(f)} ({new FileInfo(f).Length} bytes)").Order(StringComparer.Ordinal));
            recorder.Note($"  subtitle cache: {(files.Length == 0 ? "empty" : files)}");
        }

        string Show(string line)
        {
            line = line.Replace(wrapper, "<ffmpeg>", StringComparison.Ordinal);
            if (movieId is not null && pathManager.GetSubtitleFolderPath(movieId) is { } folder)
            {
                line = line.Replace(folder, "<the movie's subtitle folder>", StringComparison.Ordinal);
            }

            return _factory.Mask(line);
        }
    }

    private static string Srt(string line) => $"1\n00:00:01,000 --> 00:00:02,500\n{line}\n\n2\n00:00:03,000 --> 00:00:04,500\n{line}\n\n3\n00:00:05,000 --> 00:00:06,500\n{line}\n";

    private static string Ass(string line)
        => "[Script Info]\nScriptType: v4.00+\n\n[V4+ Styles]\nFormat: Name, Fontname, Fontsize\nStyle: Default,Arial,20\n\n[Events]\nFormat: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text\n"
            + $"Dialogue: 0,0:00:01.00,0:00:02.50,Default,,0,0,0,,{line}\nDialogue: 0,0:00:03.00,0:00:04.50,Default,,0,0,0,,{line}\n";

    private static string Sami(string line)
        => $"<SAMI>\n<HEAD><TITLE>Test</TITLE></HEAD>\n<BODY>\n<SYNC Start=1000><P Class=ENCC>{line}\n<SYNC Start=2500><P Class=ENCC>&nbsp;\n<SYNC Start=3000><P Class=ENCC>{line}\n</BODY>\n</SAMI>\n";

    private sealed class CollectingLogger : ILogger<SubtitleEncoder>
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
    public sealed class SubtitleRunsFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034
}
