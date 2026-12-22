using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using MediaBrowser.Controller;
using MediaBrowser.Providers.Trickplay;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Trickplay beyond the common cases of <see cref="TrickplayAcceptanceTests"/>: trickplay info
/// whose tiles were deleted from the data folder before the task runs again; a trickplay folder
/// next to the media holding a folder whose name is no resolution, a resolution folder with no
/// JPEG tiles, and one of the configured size whose tiles are PNG; a video in a "backdrops"
/// folder; a .strm shortcut; and an interval below one second. Each step records the trickplay
/// info and the tile files of each video.
/// </summary>
/// <remarks>
/// The server is that of <see cref="TrickplayAcceptanceTests"/>: the ffmpeg and ffprobe are the
/// stand-ins of <see cref="StandInFfmpegAcceptanceTests"/>.
/// </remarks>
public sealed class TrickplayEdgesAcceptanceTests : IClassFixture<TrickplayAcceptanceTests.TrickplayFactory>
{
    private const string Suite = "TrickplayEdges";

    private readonly TrickplayAcceptanceTests.TrickplayFactory _factory;

    public TrickplayEdgesAcceptanceTests(TrickplayAcceptanceTests.TrickplayFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task TrickplayEdges_MatchRecording()
    {
        var tools = await StandInFfmpegAcceptanceTests.PrepareAsync(_factory);
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        recorder.Note($"stand-in ffmpeg taken: {StandInFfmpegAcceptanceTests.Activate(_factory, tools)}");
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var media = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "trickplay-edges-" + Path.GetFileName(_factory.Root));

        void Video(string relative)
        {
            OfflineLibraries.Write(media, relative);
            OfflineLibraries.Write(media, relative + ".trick", "ok");
            OfflineLibraries.Write(media, relative + ".frame.jpg", Image(320, 180, SKEncodedImageFormat.Jpeg));
            OfflineLibraries.Write(media, relative + ".probe.json", """{ "streams": [ { "index": 0, "codec_name": "h264", "codec_type": "video", "width": 1280, "height": 720, "r_frame_rate": "24/1", "avg_frame_rate": "24/1" } ], "format": { "format_name": "matroska,webm", "duration": "60" } }""");
        }

        Video("local/Deleted (2020)/Deleted (2020).mkv");
        Video("local/Backdropped (2021)/Backdropped (2021).mkv");
        Video("local/Backdropped (2021)/backdrops/Loop.mkv");
        OfflineLibraries.Write(media, "local/Linked (2022)/Linked (2022).strm", Path.Combine(media, "local", "Deleted (2020)", "Deleted (2020).mkv"));
        Video("beside/Odd Folders (2020)/Odd Folders (2020).mkv");
        OfflineLibraries.Write(media, "beside/Odd Folders (2020)/Odd Folders (2020).trickplay/notes/readme.txt", "not a resolution");
        OfflineLibraries.Write(media, "beside/Odd Folders (2020)/Odd Folders (2020).trickplay/480 - 2x2/readme.txt", "no tiles");
        Video("beside/Png Tiles (2021)/Png Tiles (2021).mkv");
        OfflineLibraries.Write(media, "beside/Png Tiles (2021)/Png Tiles (2021).trickplay/320 - 2x2/0.png", Image(640, 360, SKEncodedImageFormat.Png));
        OfflineLibraries.Write(media, "beside/Png Tiles (2021)/Png Tiles (2021).trickplay/320 - 2x2/1.png", Image(640, 360, SKEncodedImageFormat.Png));

        await SetIntervalAsync(client, recorder, 10000);
        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Edges Local", "movies", Path.Combine(media, "local"));
        await OfflineLibraries.AddAsync(_factory, client, "Edges Beside", "movies", Path.Combine(media, "beside"));
        await SetLibraryAsync(client, recorder, "Edges Local", beside: false);
        await SetLibraryAsync(client, recorder, "Edges Beside", beside: true);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var videos = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie&fields=Path", token))!["Items"]!.AsArray()
            .OfType<JsonObject>()
            .Where(m => m["Path"]!.GetValue<string>().StartsWith(media, StringComparison.Ordinal))
            .Select(m => (Id: m["Id"]!.GetValue<string>(), Name: m["Name"]!.GetValue<string>(), Path: m["Path"]!.GetValue<string>()))
            .ToList();
        var backdropped = videos.First(v => v.Name == "Backdropped (2021)").Id;
        foreach (var extra in JsonNode.Parse(await client.GetStringAsync($"/Items/{backdropped}/ThemeVideos?userId={user}", token))!["Items"]!.AsArray().OfType<JsonObject>())
        {
            videos.Add((extra["Id"]!.GetValue<string>(), "theme video " + extra["Name"]!.GetValue<string>(), Path.Combine(media, "local", "Backdropped (2021)", "backdrops", "Loop.mkv")));
        }

        videos = videos.OrderBy(v => v.Name, StringComparer.Ordinal).ToList();
        recorder.Note($"videos: {string.Join(", ", videos.Select(v => v.Name))}");
        var dataFolder = _factory.Services.GetRequiredService<IServerApplicationPaths>().TrickplayPath;
        string DataFolder(string id)
        {
            var d = Guid.Parse(id).ToString("D");
            return Path.Join(dataFolder, d[..2], d);
        }

        async Task NoteAllAsync(string step)
        {
            recorder.Note($"== {step}");
            foreach (var video in videos)
            {
                var item = JsonNode.Parse(await client.GetStringAsync($"/Users/{user}/Items/{video.Id}?fields=Trickplay", token))!;
                var info = item["Trickplay"]?.AsObject().FirstOrDefault().Value as JsonObject;
                var resolutions = info is null
                    ? "none"
                    : string.Join("; ", info.Select(r => $"{r.Key}: {r.Value!["Width"]}x{r.Value!["Height"]}, tiles {r.Value!["TileWidth"]}x{r.Value!["TileHeight"]}, thumbnails {r.Value!["ThumbnailCount"]}, interval {r.Value!["Interval"]}, bandwidth {(r.Value!["Bandwidth"]!.GetValue<int>() > 0 ? "set" : "0")}"));
                recorder.Note($"-- {video.Name}: {resolutions}");
                recorder.Note($"   in the data folder: {Files(DataFolder(video.Id))}");
                recorder.Note($"   next to the media: {Files(Path.Combine(Path.GetDirectoryName(video.Path)!, Path.GetFileNameWithoutExtension(video.Path) + ".trickplay"))}");
            }
        }

        await _factory.RunTaskAsync<TrickplayImagesTask>();
        await NoteAllAsync("after the trickplay task");

        var deleted = videos.First(v => v.Name == "Deleted (2020)").Id;
        Directory.Delete(DataFolder(deleted), true);
        recorder.Note("the data folder of Deleted (2020) is deleted");
        await _factory.RunTaskAsync<TrickplayImagesTask>();
        await NoteAllAsync("after the task runs again");

        await SetIntervalAsync(client, recorder, 500);
        await SetLibraryAsync(client, recorder, "Edges Local", beside: false, duringScan: true);
        await _factory.WhileRefreshingAsync(async () =>
        {
            using var response = await client.PostAsync(new Uri($"/Items/{deleted}/Refresh?metadataRefreshMode=FullRefresh&imageRefreshMode=Default&regenerateTrickplay=true", UriKind.Relative), null, token);
            recorder.Note($"regenerate trickplay of Deleted (2020): {(int)response.StatusCode}");
        });
        var interval = JsonNode.Parse(await client.GetStringAsync("/System/Configuration", token))!["TrickplayOptions"]!["Interval"];
        recorder.Note($"configured interval afterwards: {interval}");
        await NoteAllAsync("after regenerating with an interval of half a second");

        recorder.Verify(Suite, "flow-trickplay-edges");
    }

    private static string Files(string folder)
    {
        if (!Directory.Exists(folder))
        {
            return "no folder";
        }

        var files = Directory.GetFileSystemEntries(folder, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(folder, f).Replace('\\', '/') + (Directory.Exists(f) ? "/" : string.Empty))
            .Order(StringComparer.Ordinal)
            .ToList();
        return files.Count == 0 ? "empty folder" : string.Join(", ", files);
    }

    private static byte[] Image(int width, int height, SKEncodedImageFormat format)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(SKColors.SeaGreen);
        using var data = bitmap.Encode(format, 90);
        return data.ToArray();
    }

    private static async Task SetIntervalAsync(HttpClient client, HttpRecorder recorder, int interval)
    {
        var token = TestContext.Current.CancellationToken;
        var configuration = JsonNode.Parse(await client.GetStringAsync("/System/Configuration", token))!.AsObject();
        var options = configuration["TrickplayOptions"]!.AsObject();
        options["ScanBehavior"] = "Blocking";
        options["WidthResolutions"] = new JsonArray(320);
        options["TileWidth"] = 2;
        options["TileHeight"] = 2;
        options["Interval"] = interval;
        options["ProcessThreads"] = 1;
        options["EnableKeyFrameOnlyExtraction"] = false;
        using var content = new StringContent(configuration.ToJsonString(), Encoding.UTF8, "application/json");
        using var response = await client.PostAsync(new Uri("/System/Configuration", UriKind.Relative), content, token);
        recorder.Note($"trickplay options (320 wide, 2x2 tiles, every {interval} ms): {(int)response.StatusCode}");
    }

    private static async Task SetLibraryAsync(HttpClient client, HttpRecorder recorder, string name, bool beside, bool duringScan = false)
    {
        var token = TestContext.Current.CancellationToken;
        var folder = JsonNode.Parse(await client.GetStringAsync("/Library/VirtualFolders", token))!.AsArray().First(f => f!["Name"]!.GetValue<string>() == name)!;
        var options = folder["LibraryOptions"]!.AsObject();
        options["EnableTrickplayImageExtraction"] = true;
        options["ExtractTrickplayImagesDuringLibraryScan"] = duringScan;
        options["SaveTrickplayWithMedia"] = beside;
        var body = new JsonObject { ["Id"] = folder["ItemId"]!.GetValue<string>(), ["LibraryOptions"] = options.DeepClone() };
        using var content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        using var response = await client.PostAsync(new Uri("/Library/VirtualFolders/LibraryOptions", UriKind.Relative), content, token);
        recorder.Note($"{name}: extraction on, during scan {duringScan}, next to the media {beside}: {(int)response.StatusCode}");
    }
}
