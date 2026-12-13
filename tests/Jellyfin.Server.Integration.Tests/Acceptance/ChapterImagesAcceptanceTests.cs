using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Emby.Server.Implementations.ScheduledTasks.Tasks;
using SkiaSharp;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Chapters and their images, with ffmpeg present: a video whose probe gives chapters (one named
/// with a time, one without a name, one past the end), one without chapters that gets dummy
/// chapters, one too long for dummy chapters, one whose chapters are under a second apart, and
/// one whose image grab fails; extracted during the scan, then by the chapter image task after
/// the failing grab starts to work.
/// Recorded: each video's chapters, whether they have images, and the first chapter image.
/// </summary>
/// <remarks>
/// The ffmpeg and ffprobe are the stand-ins of <see cref="StandInFfmpegAcceptanceTests"/>; the
/// stand-in ffmpeg copies the JPEG next to each file as the grabbed frame.
/// </remarks>
public sealed class ChapterImagesAcceptanceTests : IClassFixture<ChapterImagesAcceptanceTests.ChapterImagesFactory>
{
    private const string Suite = "ChapterImages";

    private readonly ChapterImagesFactory _factory;

    public ChapterImagesAcceptanceTests(ChapterImagesFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ChapterImages_MatchRecording()
    {
        var tools = await StandInFfmpegAcceptanceTests.PrepareAsync(_factory);
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        recorder.Note($"stand-in ffmpeg taken: {StandInFfmpegAcceptanceTests.Activate(_factory, tools)}");
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "chapter-images-" + Path.GetFileName(_factory.Root));

        static string Chapter(double start, double end, string? title)
            => $$"""{ "id": 0, "time_base": "1/1000", "start_time": "{{start.ToString("0.000", CultureInfo.InvariantCulture)}}", "end_time": "{{end.ToString("0.000", CultureInfo.InvariantCulture)}}"{{(title is null ? string.Empty : $", \"tags\": {{ \"title\": \"{title}\" }}")}} }""";

        void Movie(string name, string mode, double duration, params string[] chapters)
        {
            var relative = $"{name}/{name}.mkv";
            OfflineLibraries.Write(root, relative);
            OfflineLibraries.Write(root, relative + ".image", mode);
            OfflineLibraries.Write(root, relative + ".frame.jpg", Jpeg(320, 180));
            OfflineLibraries.Write(root, relative + ".probe.json", $$"""
                { "streams": [ { "index": 0, "codec_name": "h264", "codec_type": "video", "width": 1280, "height": 720, "r_frame_rate": "24/1", "avg_frame_rate": "24/1" } ],
                  "chapters": [ {{string.Join(", ", chapters)}} ],
                  "format": { "format_name": "matroska,webm", "duration": "{{duration}}" } }
                """);
        }

        Movie("Chaptered (2020)", "ok", 600, Chapter(0, 120, "Opening"), Chapter(120, 300, "00:02:00.000"), Chapter(300, 590, null), Chapter(700, 800, "Past the End"));
        Movie("Plain (2021)", "ok", 600);
        Movie("Endless (2022)", "ok", 50000);
        Movie("Dense (2023)", "ok", 600, Chapter(0, 0.4, "One"), Chapter(0.4, 0.8, "Two"), Chapter(0.8, 600, "Three"));
        Movie("Unreadable (2024)", "fail", 600, Chapter(0, 300, "First"), Chapter(300, 600, "Second"));

        await SetDummyChaptersAsync(client, recorder, 120);
        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Chapter Image Movies", "movies", root);
        await SetExtractionAsync(client, recorder, duringScan: true);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var movies = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie&fields=Path", token))!["Items"]!.AsArray()
            .OfType<JsonObject>()
            .Where(m => m["Path"]!.GetValue<string>().StartsWith(root, StringComparison.Ordinal))
            .OrderBy(m => m["Name"]!.GetValue<string>(), StringComparer.Ordinal)
            .Select(m => (Id: m["Id"]!.GetValue<string>(), Name: m["Name"]!.GetValue<string>()))
            .ToList();

        async Task NoteAsync(string step)
        {
            recorder.Note($"== {step}");
            foreach (var movie in movies)
            {
                var item = JsonNode.Parse(await client.GetStringAsync($"/Users/{user}/Items/{movie.Id}?fields=Chapters", token))!;
                var chapters = (item["Chapters"] as JsonArray ?? []).OfType<JsonObject>()
                    .Select(c => $"{c["Name"]} at {(c["StartPositionTicks"]!.GetValue<long>() / 10_000_000.0).ToString("0.0", CultureInfo.InvariantCulture)} s{(c["ImageTag"] is null ? string.Empty : " (image)")}")
                    .ToList();
                using var response = await client.GetAsync(new Uri($"/Items/{movie.Id}/Images/Chapter/0", UriKind.Relative), token);
                var bytes = await response.Content.ReadAsByteArrayAsync(token);
                var image = response.IsSuccessStatusCode ? $"{SKBitmap.DecodeBounds(bytes).Width}x{SKBitmap.DecodeBounds(bytes).Height}" : "none";
                recorder.Note($"{movie.Name}: {(chapters.Count == 0 ? "no chapters" : string.Join("; ", chapters))}; first chapter image {(int)response.StatusCode}, {image}");
            }
        }

        await NoteAsync("after the scan");

        OfflineLibraries.Write(root, "Unreadable (2024)/Unreadable (2024).mkv.image", "ok");
        await SetExtractionAsync(client, recorder, duringScan: false);
        await _factory.RunTaskAsync<ChapterImagesTask>();
        await NoteAsync("after the chapter image task, with the failing grab working again");

        recorder.Verify(Suite, "flow-chapter-images");
    }

    private static byte[] Jpeg(int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(SKColors.Goldenrod);
        using var data = bitmap.Encode(SKEncodedImageFormat.Jpeg, 90);
        return data.ToArray();
    }

    private static async Task SetDummyChaptersAsync(HttpClient client, HttpRecorder recorder, int seconds)
    {
        var token = TestContext.Current.CancellationToken;
        var configuration = JsonNode.Parse(await client.GetStringAsync("/System/Configuration", token))!.AsObject();
        configuration["DummyChapterDuration"] = seconds;
        using var content = new StringContent(configuration.ToJsonString(), Encoding.UTF8, "application/json");
        using var response = await client.PostAsync(new Uri("/System/Configuration", UriKind.Relative), content, token);
        recorder.Note($"dummy chapters every {seconds} s: {(int)response.StatusCode}");
    }

    private static async Task SetExtractionAsync(HttpClient client, HttpRecorder recorder, bool duringScan)
    {
        var token = TestContext.Current.CancellationToken;
        var folder = JsonNode.Parse(await client.GetStringAsync("/Library/VirtualFolders", token))!.AsArray().First(f => f!["Name"]!.GetValue<string>() == "Chapter Image Movies")!;
        var options = folder["LibraryOptions"]!.AsObject();
        options["EnableChapterImageExtraction"] = true;
        options["ExtractChapterImagesDuringLibraryScan"] = duringScan;
        var body = new JsonObject { ["Id"] = folder["ItemId"]!.GetValue<string>(), ["LibraryOptions"] = options.DeepClone() };
        using var content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        using var response = await client.PostAsync(new Uri("/Library/VirtualFolders/LibraryOptions", UriKind.Relative), content, token);
        recorder.Note($"chapter image extraction on, during the scan {duringScan}: {(int)response.StatusCode}");
    }

#pragma warning disable CA1034 // Nested types should not be visible: the fixture belongs to this suite alone.
    /// <summary>
    /// The acceptance server of this suite alone, as it takes the stand-in for ffmpeg as its ffmpeg.
    /// </summary>
    public sealed class ChapterImagesFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034
}
