using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Emby.Server.Implementations.ScheduledTasks.Tasks;
using Jellyfin.Data.Enums;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Chapters;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Globalization;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SkiaSharp;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// How the chapter image task goes through the videos and what it reports: a run cancelled before
/// it starts; a run whose second video finds the server shutting down (the chapter manager throws
/// ObjectDisposedException); and a run over a movie, the two versions of another movie and a movie
/// whose grab fails, after the cache folder that holds the failure list was removed. Recorded: per
/// run, how it ended, the progress, the task's log lines, how often the chapter manager was asked,
/// which chapters have images, and the failure list.
/// </summary>
/// <remarks>
/// A class of its own. The task is made in process with a logger of its own and a chapter manager
/// that passes calls on to the server's, so that the second run can be made to fail. The ffmpeg
/// and ffprobe are the stand-ins of <see cref="StandInFfmpegAcceptanceTests"/>.
/// </remarks>
public sealed class ChapterTaskRunsAcceptanceTests : IClassFixture<ChapterTaskRunsAcceptanceTests.ChapterTaskRunsFactory>
{
    private const string Suite = "ChapterTaskRuns";

    private const string Library = "Chapter Task Movies";

    private readonly ChapterTaskRunsFactory _factory;

    public ChapterTaskRunsAcceptanceTests(ChapterTaskRunsFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ChapterTaskRuns_MatchRecording()
    {
        var tools = await StandInFfmpegAcceptanceTests.PrepareAsync(_factory);
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        recorder.Note($"stand-in ffmpeg taken: {StandInFfmpegAcceptanceTests.Activate(_factory, tools)}");
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "chapter-task-runs-" + Path.GetFileName(_factory.Root));
        var libraryManager = _factory.Services.GetRequiredService<ILibraryManager>();
        var chapterManager = _factory.Services.GetRequiredService<IChapterManager>();
        var appPaths = _factory.Services.GetRequiredService<IApplicationPaths>();
        var failures = Path.Combine(appPaths.CachePath, "chapter-failures.txt");

        static string Chapter(double start, double end, string title)
            => $$"""{ "id": 0, "time_base": "1/1000", "start_time": "{{start.ToString("0.000", CultureInfo.InvariantCulture)}}", "end_time": "{{end.ToString("0.000", CultureInfo.InvariantCulture)}}", "tags": { "title": "{{title}}" } }""";

        void Video(string relative, string mode)
        {
            OfflineLibraries.Write(root, relative);
            OfflineLibraries.Write(root, relative + ".image", mode);
            OfflineLibraries.Write(root, relative + ".frame.jpg", Jpeg(320, 180));
            OfflineLibraries.Write(root, relative + ".probe.json", $$"""
                { "streams": [ { "index": 0, "codec_name": "h264", "codec_type": "video", "width": 1280, "height": 720, "r_frame_rate": "24/1", "avg_frame_rate": "24/1" } ],
                  "chapters": [ {{Chapter(0, 300, "Opening")}}, {{Chapter(300, 600, "Closing")}} ],
                  "format": { "format_name": "matroska,webm", "duration": "600" } }
                """);
        }

        var files = new[]
        {
            "Plain (2020)/Plain (2020).mkv",
            "Versioned (2021)/Versioned (2021) - 1080p.mkv",
            "Versioned (2021)/Versioned (2021) - 2160p.mkv",
            "Failing (2022)/Failing (2022).mkv",
        };
        foreach (var file in files)
        {
            Video(file, file.StartsWith("Failing", StringComparison.Ordinal) ? "fail" : "ok");
        }

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, Library, "movies", root);
        await SetExtractionAsync();
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var all = libraryManager.GetItemList(new InternalItemsQuery { MediaTypes = [MediaType.Video], Recursive = true, IncludeOwnedItems = true })
            .Where(i => i.Path?.StartsWith(root, StringComparison.Ordinal) == true)
            .ToList();
        var videos = files.Select(f => (Name: Path.GetFileName(f), Item: all.FirstOrDefault(i => i.Path == Path.Combine(root, f.Replace('/', Path.DirectorySeparatorChar))))).ToList();
        foreach (var (name, item) in videos)
        {
            recorder.Note($"{name}: {(item is null ? "not in the library" : item is Video { OwnerId: var owner, PrimaryVersionId: var primary } ? $"a video{(owner.Equals(Guid.Empty) ? string.Empty : ", owned")}{(primary.HasValue ? ", an alternate version" : string.Empty)}" : item.GetType().Name)}");
        }

        await NoteAsync("after the scan, which extracts no chapter images");

        using (var cancelled = new CancellationTokenSource())
        {
            await cancelled.CancelAsync();
            await RunAsync("a run cancelled before it starts", disposedAt: 0, cancelled.Token);
        }

        await RunAsync("a run that finds the server shut down at its second video", disposedAt: 2, token);

        Directory.Delete(appPaths.CachePath, true);
        recorder.Note($"cache folder removed: {!Directory.Exists(appPaths.CachePath)}");
        await RunAsync("a run over every video", disposedAt: 0, token);
        recorder.Note($"cache folder there again: {Directory.Exists(appPaths.CachePath)}");

        recorder.Verify(Suite, "flow-chapter-task-runs");

        async Task RunAsync(string step, int disposedAt, CancellationToken runToken)
        {
            recorder.Note($"== {step}");
            var logger = new CollectingLogger();
            var progress = new List<double>();
            var counting = new CountingChapterManager(chapterManager, disposedAt);
            var task = new ChapterImagesTask(
                logger,
                libraryManager,
                appPaths,
                counting,
                _factory.Services.GetRequiredService<IFileSystem>(),
                _factory.Services.GetRequiredService<ILocalizationManager>());
            try
            {
                await task.ExecuteAsync(new Progress(progress), runToken);
                recorder.Note("the run ended");
            }
            catch (OperationCanceledException ex)
            {
                recorder.Note($"the run threw {ex.GetType().Name}");
            }

            recorder.Note("progress reported: " + string.Join(" ", progress.Select(v => v.ToString("0.##", CultureInfo.InvariantCulture))));
            recorder.Note($"chapter manager asked to refresh images: {counting.Calls} times");
            foreach (var line in logger.Lines)
            {
                recorder.Note("log " + line);
            }

            await NoteAsync("after it");
        }

        async Task NoteAsync(string step)
        {
            recorder.Note($"-- {step}");
            foreach (var (name, item) in videos)
            {
                var chapters = item is null ? [] : chapterManager.GetChapters(item.Id);
                var shown = chapters.Select(c => $"{c.Name}{(c.ImagePath is null ? string.Empty : File.Exists(c.ImagePath) ? " (image)" : " (missing image)")}");
                recorder.Note($"{name}: {(chapters.Count == 0 ? "no chapters" : string.Join("; ", shown))}");
            }

            if (!File.Exists(failures))
            {
                recorder.Note("failure list: none");
                return;
            }

            var keys = (await File.ReadAllTextAsync(failures, token)).Split('|')
                .Select(key => videos.FirstOrDefault(v => v.Item?.Path is { } path && key.StartsWith(path, StringComparison.Ordinal)).Name ?? "an unknown key");
            recorder.Note($"failure list: {string.Join(", ", keys)}");
        }

        async Task SetExtractionAsync()
        {
            var folder = JsonNode.Parse(await client.GetStringAsync("/Library/VirtualFolders", token))!.AsArray().First(f => f!["Name"]!.GetValue<string>() == Library)!;
            var options = folder["LibraryOptions"]!.AsObject();
            options["EnableChapterImageExtraction"] = true;
            options["ExtractChapterImagesDuringLibraryScan"] = false;
            var body = new JsonObject { ["Id"] = folder["ItemId"]!.GetValue<string>(), ["LibraryOptions"] = options.DeepClone() };
            using var content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
            using var response = await client.PostAsync(new Uri("/Library/VirtualFolders/LibraryOptions", UriKind.Relative), content, token);
            recorder.Note($"chapter image extraction on, not during the scan: {(int)response.StatusCode}");
        }
    }

    private static byte[] Jpeg(int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(SKColors.Teal);
        using var data = bitmap.Encode(SKEncodedImageFormat.Jpeg, 90);
        return data.ToArray();
    }

    private sealed class Progress(List<double> values) : IProgress<double>
    {
        public void Report(double value) => values.Add(value);
    }

    /// <summary>
    /// Passes every call on to the server's chapter manager, counting the image refreshes; when
    /// asked, the refresh with that number throws as a disposed server does.
    /// </summary>
    private sealed class CountingChapterManager(IChapterManager inner, int disposedAt) : IChapterManager
    {
        public int Calls { get; private set; }

        public bool Supports(BaseItem item) => inner.Supports(item);

        public void SaveChapters(BaseItem item, IReadOnlyList<ChapterInfo> chapters) => inner.SaveChapters(item, chapters);

        public ChapterInfo? GetChapter(Guid baseItemId, int index) => inner.GetChapter(baseItemId, index);

        public IReadOnlyList<ChapterInfo> GetChapters(Guid baseItemId) => inner.GetChapters(baseItemId);

        public Task<bool> RefreshChapterImages(Video video, IDirectoryService directoryService, IReadOnlyList<ChapterInfo> chapters, bool extractImages, bool saveChapters, CancellationToken cancellationToken)
        {
            Calls++;
            if (disposedAt > 0 && Calls < disposedAt)
            {
                // The videos before the failing one are passed over, so that which video comes first does not matter.
                return Task.FromResult(true);
            }

            if (Calls == disposedAt)
            {
                ObjectDisposedException.ThrowIf(true, this);
            }

            return inner.RefreshChapterImages(video, directoryService, chapters, extractImages, saveChapters, cancellationToken);
        }

        public Task DeleteChapterDataAsync(Guid itemId, CancellationToken cancellationToken) => inner.DeleteChapterDataAsync(itemId, cancellationToken);
    }

    private sealed class CollectingLogger : ILogger<ChapterImagesTask>
    {
        private readonly ConcurrentQueue<string> _lines = new();

        public IEnumerable<string> Lines => _lines;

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
    public sealed class ChapterTaskRunsFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034
}
