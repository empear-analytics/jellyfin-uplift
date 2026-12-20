using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Emby.Server.Implementations.ScheduledTasks.Tasks;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Chapters;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// The chapter image task over several runs, with chapter images extracted by the task only: a
/// movie whose grab works, its extra, and two movies whose grab fails. The failures are kept in the
/// task's failure list; a movie on it is passed over after its grab works again, until its file
/// changes; a chapter image removed from disk is extracted again; and turning extraction off takes
/// the images away. Recorded: after each run, which chapters have images, and the failure list.
/// </summary>
/// <remarks>
/// The ffmpeg and ffprobe are the stand-ins of <see cref="StandInFfmpegAcceptanceTests"/>. The
/// failure list keys a video by its path and modified time; it is recorded as the file names, and
/// whether the time is the video's current one.
/// </remarks>
public sealed class ChapterFailuresAcceptanceTests : IClassFixture<ChapterFailuresAcceptanceTests.ChapterFailuresFactory>
{
    private const string Suite = "ChapterFailures";

    private const string Library = "Chapter Failure Movies";

    private readonly ChapterFailuresFactory _factory;

    public ChapterFailuresAcceptanceTests(ChapterFailuresFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ChapterFailures_MatchRecording()
    {
        var tools = await StandInFfmpegAcceptanceTests.PrepareAsync(_factory);
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        recorder.Note($"stand-in ffmpeg taken: {StandInFfmpegAcceptanceTests.Activate(_factory, tools)}");
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "chapter-failures-" + Path.GetFileName(_factory.Root));
        var libraryManager = _factory.Services.GetRequiredService<ILibraryManager>();
        var chapterManager = _factory.Services.GetRequiredService<IChapterManager>();
        var failures = Path.Combine(_factory.Services.GetRequiredService<IApplicationPaths>().CachePath, "chapter-failures.txt");

        static string Chapter(double start, double end, string title)
            => $$"""{ "id": 0, "time_base": "1/1000", "start_time": "{{start.ToString("0.000", CultureInfo.InvariantCulture)}}", "end_time": "{{end.ToString("0.000", CultureInfo.InvariantCulture)}}", "tags": { "title": "{{title}}" } }""";

        void Video(string relative, string mode)
        {
            OfflineLibraries.Write(root, relative);
            OfflineLibraries.Write(root, relative + ".image", mode);
            OfflineLibraries.Write(root, relative + ".frame.jpg", Jpeg(320, 180));
            OfflineLibraries.Write(root, relative + ".probe.json", $$"""
                { "streams": [ { "index": 0, "codec_name": "h264", "codec_type": "video", "width": 1280, "height": 720, "r_frame_rate": "24/1", "avg_frame_rate": "24/1" } ],
                  "chapters": [ {{Chapter(0, 200, "First")}}, {{Chapter(200, 400, "Second")}}, {{Chapter(400, 600, "Third")}} ],
                  "format": { "format_name": "matroska,webm", "duration": "600" } }
                """);
        }

        Video("Working (2020)/Working (2020).mkv", "ok");
        Video("Working (2020)/extras/Making Of.mkv", "ok");
        Video("Failing (2021)/Failing (2021).mkv", "fail");
        Video("Stubborn (2022)/Stubborn (2022).mkv", "fail");

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, Library, "movies", root);
        await SetExtractionAsync(enabled: true);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var movies = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie&fields=Path", token))!["Items"]!.AsArray()
            .OfType<JsonObject>()
            .Where(m => m["Path"]!.GetValue<string>().StartsWith(root, StringComparison.Ordinal))
            .Select(m => (Id: Guid.Parse(m["Id"]!.GetValue<string>()), Name: m["Name"]!.GetValue<string>()))
            .ToList();
        var working = movies.First(m => m.Name.StartsWith("Working", StringComparison.Ordinal)).Id;
        var extras = JsonNode.Parse(await client.GetStringAsync($"/Items/{working:N}/SpecialFeatures?userId={user}", token))!.AsArray()
            .OfType<JsonObject>()
            .Select(e => (Id: Guid.Parse(e["Id"]!.GetValue<string>()), Name: "extra " + e["Name"]!.GetValue<string>()));
        var videos = movies.Concat(extras).OrderBy(v => v.Name, StringComparer.Ordinal).ToList();

        await NoteAsync("after the scan, which extracts no chapter images");

        await _factory.RunTaskAsync<ChapterImagesTask>();
        await NoteAsync("after the first run of the task");

        OfflineLibraries.Write(root, "Failing (2021)/Failing (2021).mkv.image", "ok");
        OfflineLibraries.Write(root, "Stubborn (2022)/Stubborn (2022).mkv.image", "ok");
        await _factory.RunTaskAsync<ChapterImagesTask>();
        await NoteAsync("after a run with every grab working again");

        File.SetLastWriteTimeUtc(Path.Combine(root, "Failing (2021)", "Failing (2021).mkv"), new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc));
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
        await _factory.RunTaskAsync<ChapterImagesTask>();
        await NoteAsync("after the failing movie's file changed, a scan, and a run");

        var second = chapterManager.GetChapters(working)[1].ImagePath;
        recorder.Note($"second chapter image of the working movie removed from disk: {second is not null && File.Exists(second)}");
        if (second is not null)
        {
            File.Delete(second);
        }

        await _factory.RunTaskAsync<ChapterImagesTask>();
        await NoteAsync("after a run with that image gone");

        await SetExtractionAsync(enabled: false);
        await _factory.RunTaskAsync<ChapterImagesTask>();
        await NoteAsync("after a run with extraction turned off");
        recorder.Note($"that image is on disk: {second is not null && File.Exists(second)}");

        recorder.Verify(Suite, "flow-chapter-failures");

        async Task NoteAsync(string step)
        {
            recorder.Note($"== {step}");
            foreach (var (id, name) in videos)
            {
                var chapters = chapterManager.GetChapters(id);
                var shown = chapters.Select(c => $"{c.Name}{(c.ImagePath is null ? string.Empty : File.Exists(c.ImagePath) ? " (image)" : " (missing image)")}");
                recorder.Note($"{name}: {(chapters.Count == 0 ? "no chapters" : string.Join("; ", shown))}");
            }

            if (!File.Exists(failures))
            {
                recorder.Note("failure list: none");
                return;
            }

            var keys = new List<string>();
            foreach (var key in (await File.ReadAllTextAsync(failures, token)).Split('|'))
            {
                var video = videos.Select(v => libraryManager.GetItemById(v.Id)).FirstOrDefault(v => v?.Path is { } path && key.StartsWith(path, StringComparison.Ordinal));
                keys.Add(video is null
                    ? "an unknown key"
                    : $"{Path.GetFileName(video.Path)} with {(key == video.Path + video.DateModified.Ticks.ToString(CultureInfo.InvariantCulture) ? "its current" : "an older")} modified time");
            }

            recorder.Note($"failure list: {string.Join(", ", keys)}");
        }

        async Task SetExtractionAsync(bool enabled)
        {
            var folder = JsonNode.Parse(await client.GetStringAsync("/Library/VirtualFolders", token))!.AsArray().First(f => f!["Name"]!.GetValue<string>() == Library)!;
            var options = folder["LibraryOptions"]!.AsObject();
            options["EnableChapterImageExtraction"] = enabled;
            options["ExtractChapterImagesDuringLibraryScan"] = false;
            var body = new JsonObject { ["Id"] = folder["ItemId"]!.GetValue<string>(), ["LibraryOptions"] = options.DeepClone() };
            using var content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
            using var response = await client.PostAsync(new Uri("/Library/VirtualFolders/LibraryOptions", UriKind.Relative), content, token);
            recorder.Note($"chapter image extraction {(enabled ? "on" : "off")}, not during the scan: {(int)response.StatusCode}");
        }
    }

    private static byte[] Jpeg(int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(SKColors.Teal);
        using var data = bitmap.Encode(SKEncodedImageFormat.Jpeg, 90);
        return data.ToArray();
    }

#pragma warning disable CA1034 // Nested types should not be visible: the fixture belongs to this suite alone.
    /// <summary>
    /// The acceptance server of this suite alone, as it takes the stand-in for ffmpeg as its ffmpeg.
    /// </summary>
    public sealed class ChapterFailuresFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034
}
