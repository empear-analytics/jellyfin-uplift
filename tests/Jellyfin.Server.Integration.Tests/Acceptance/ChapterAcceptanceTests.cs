using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Chapters;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.IO;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Acceptance tests for chapters and their images: chapters past the run time, chapters too
/// close together to be worth an image, chapter images already on disk and stale ones, and the
/// scheduled task that extracts them, with chapter image extraction on and then off.
/// </summary>
/// <remarks>
/// A class of its own, with a library of its own. The movies are not real, so their run times,
/// video streams and chapters are set through the server's services, as a probe would. There is
/// no ffmpeg, so an extraction the server attempts fails, and is remembered as failed. Chapter
/// image file names hold the movie's modified time, so only their number is noted. Set
/// JELLYFIN_ACCEPTANCE_RECORD=1 to (re)record.
/// </remarks>
[TestCaseOrderer(typeof(OrdinalTestCaseOrderer))]
public sealed class ChapterAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "Chapters";

    private static readonly long _minute = TimeSpan.FromMinutes(1).Ticks;

    private readonly AcceptanceApplicationFactory _factory;

    public ChapterAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Chapters_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "chapters-" + Path.GetFileName(_factory.Root));
        var names = new[] { "Chaptered (2001)", "Close Chapters (2002)", "Pre Imaged (2003)", "No Chapters (2004)", "No Video (2005)" };
        foreach (var name in names)
        {
            OfflineLibraries.Write(root, $"{name}/{name}.mkv", "not real media");
        }

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Chapter Movies", "movies", root);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
        await SetExtractionAsync(client, recorder, true);

        var libraryManager = _factory.Services.GetRequiredService<ILibraryManager>();
        var chapterManager = _factory.Services.GetRequiredService<IChapterManager>();
        var pathManager = _factory.Services.GetRequiredService<IPathManager>();
        var streams = _factory.Services.GetRequiredService<IMediaStreamRepository>();
        var movies = libraryManager.GetItemList(new InternalItemsQuery { IncludeItemTypes = [Jellyfin.Data.Enums.BaseItemKind.Movie], Recursive = true })
            .OfType<Video>()
            .Where(v => v.Path.StartsWith(root, StringComparison.Ordinal))
            .ToDictionary(v => Path.GetFileName(Path.GetDirectoryName(v.Path)!), StringComparer.Ordinal);

        async Task PrepareAsync(string name, bool withVideo, params long[] starts)
        {
            var movie = movies[name];
            movie.RunTimeTicks = 60 * _minute;
            await movie.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, CancellationToken.None);
            if (withVideo)
            {
                streams.SaveMediaStreams(movie.Id, [new MediaStream { Index = 0, Type = MediaStreamType.Video, Codec = "h264", Width = 1280, Height = 720, IsDefault = true }], CancellationToken.None);
            }

            chapterManager.SaveChapters(movie, [.. starts.Select((start, i) => new ChapterInfo { StartPositionTicks = start, Name = $"Chapter {i + 1}" })]);
        }

        await PrepareAsync("Chaptered (2001)", true, 0, 5 * _minute, 10 * _minute, 120 * _minute);
        await PrepareAsync("Close Chapters (2002)", true, 0, TimeSpan.FromMilliseconds(200).Ticks, TimeSpan.FromMilliseconds(400).Ticks);
        await PrepareAsync("Pre Imaged (2003)", true, 0, 20 * _minute);
        await PrepareAsync("No Chapters (2004)", true);
        await PrepareAsync("No Video (2005)", false, 0, 30 * _minute);

        // Images already on disk for both chapters of one movie, and a stale one beside them.
        var preImaged = movies["Pre Imaged (2003)"];
        foreach (var start in new[] { 0, 20 * _minute })
        {
            var path = pathManager.GetChapterImagePath(preImaged, start);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllBytesAsync(path, Jpeg(), token);
        }

        var stale = pathManager.GetChapterImagePath(preImaged, 99 * _minute);
        await File.WriteAllTextAsync(stale, "stale", token);

        async Task NoteAsync(string title)
        {
            recorder.Note("-- " + title);
            foreach (var name in names)
            {
                var item = JsonNode.Parse(await client.GetStringAsync($"/Items/{movies[name].Id:N}?userId={user}&fields=Chapters", token))!;
                var chapters = item["Chapters"]!.AsArray().Select(c => $"{c!["Name"]}@{(long)c["StartPositionTicks"]! / TimeSpan.TicksPerSecond}s{(c["ImageTag"] is null ? string.Empty : " +image")}");
                var folder = pathManager.GetChapterImageFolderPath(movies[name]);
                var files = Directory.Exists(folder) ? Directory.GetFiles(folder).Length : 0;
                recorder.Note($"{name}: {string.Join(", ", chapters)}; image files: {files}");
            }
        }

        await NoteAsync("before the task");
        await RunTaskAsync(client, recorder);
        await NoteAsync("after the task");
        await RunTaskAsync(client, recorder);
        await NoteAsync("after the task again (failed extractions are not tried again)");

        var id = movies["Pre Imaged (2003)"].Id.ToString("N");
        await recorder.SendAsync(HttpMethod.Get, $"/Items/{id}/Images/Chapter/0");
        await recorder.SendAsync(HttpMethod.Get, $"/Items/{id}/Images/Chapter/1");
        await recorder.SendAsync(HttpMethod.Get, $"/Items/{id}/Images/Chapter/5");
        await recorder.SendAsync(HttpMethod.Get, $"/Items/{movies["Chaptered (2001)"].Id:N}/Images/Chapter/0");

        await SetExtractionAsync(client, recorder, false);
        await RunTaskAsync(client, recorder);
        await NoteAsync("after the task with extraction off");

        recorder.Verify(Suite, "flow-chapters");
    }

    private static byte[] Jpeg()
    {
        using var bitmap = new SKBitmap(16, 9);
        bitmap.Erase(SKColors.SteelBlue);
        using var data = bitmap.Encode(SKEncodedImageFormat.Jpeg, 90);
        return data.ToArray();
    }

    private static async Task SetExtractionAsync(HttpClient client, HttpRecorder recorder, bool enabled)
    {
        var token = TestContext.Current.CancellationToken;
        var folder = JsonNode.Parse(await client.GetStringAsync("/Library/VirtualFolders", token))!.AsArray().First(f => f!["Name"]!.GetValue<string>() == "Chapter Movies")!;
        var options = folder["LibraryOptions"]!.AsObject();
        options["EnableChapterImageExtraction"] = enabled;
        options["ExtractChapterImagesDuringLibraryScan"] = false;
        var body = new JsonObject { ["Id"] = folder["ItemId"]!.GetValue<string>(), ["LibraryOptions"] = options.DeepClone() };
        using var response = await client.PostAsync(new Uri("/Library/VirtualFolders/LibraryOptions", UriKind.Relative), new StringContent(body.ToJsonString(), System.Text.Encoding.UTF8, "application/json"), token);
        recorder.Note($"chapter image extraction {(enabled ? "on" : "off")}: {(int)response.StatusCode}");
    }

    private static async Task RunTaskAsync(HttpClient client, HttpRecorder recorder)
    {
        var token = TestContext.Current.CancellationToken;
        var tasks = JsonNode.Parse(await client.GetStringAsync("/ScheduledTasks", token))!.AsArray();
        var task = tasks.First(t => t!["Key"]!.GetValue<string>() == "RefreshChapterImages")!;
        var id = task["Id"]!.GetValue<string>();
        var before = task["LastExecutionResult"]?["EndTimeUtc"]?.GetValue<string>();
        using (await client.PostAsync(new Uri($"/ScheduledTasks/Running/{id}", UriKind.Relative), null, token))
        {
        }

        for (var attempt = 0; attempt < 600; attempt++)
        {
            var state = JsonNode.Parse(await client.GetStringAsync($"/ScheduledTasks/{id}", token))!;
            var end = state["LastExecutionResult"]?["EndTimeUtc"]?.GetValue<string>();
            if (state["State"]!.GetValue<string>() == "Idle" && end is not null && end != before)
            {
                recorder.Note($"chapter image task: {state["LastExecutionResult"]!["Status"]}");
                return;
            }

            await Task.Delay(100, token);
        }

        recorder.Note("chapter image task: did not finish");
    }
}
