using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using SkiaSharp;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Images taken from the picture streams inside videos when only the embedded image extractor
/// may fetch images: a movie whose picture streams are labelled as poster, backdrop and logo (in
/// JPEG, PNG and WebP), a movie whose only picture stream has a label the server does not know,
/// an episode with a labelled backdrop, and a DVD folder. Recorded: the images each item ends up
/// with, by type and file extension.
/// </summary>
/// <remarks>
/// The ffmpeg and ffprobe are the stand-ins of <see cref="StandInFfmpegAcceptanceTests"/>; the
/// stand-in ffmpeg copies the JPEG next to each file as the extracted picture.
/// </remarks>
public sealed class EmbeddedImageStreamsAcceptanceTests : IClassFixture<VideoImagesAcceptanceTests.VideoImagesFactory>
{
    private const string Suite = "EmbeddedImageStreams";

    private readonly VideoImagesAcceptanceTests.VideoImagesFactory _factory;

    public EmbeddedImageStreamsAcceptanceTests(VideoImagesAcceptanceTests.VideoImagesFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task EmbeddedImageStreams_MatchRecording()
    {
        var tools = await StandInFfmpegAcceptanceTests.PrepareAsync(_factory);
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        recorder.Note($"stand-in ffmpeg taken: {StandInFfmpegAcceptanceTests.Activate(_factory, tools)}");
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "embedded-image-streams-" + Path.GetFileName(_factory.Root));

        static string Picture(int index, string codec, string comment)
            => $$""", { "index": {{index}}, "codec_name": "{{codec}}", "codec_type": "video", "width": 400, "height": 400, "disposition": { "attached_pic": 1 }, "tags": { "comment": "{{comment}}" } }""";

        void Video(string relative, string pictures)
        {
            OfflineLibraries.Write(root, relative);
            OfflineLibraries.Write(root, relative + ".image", "ok");
            OfflineLibraries.Write(root, relative + ".frame.jpg", Jpeg(400, 400));
            OfflineLibraries.Write(root, relative + ".probe.json", $$"""
                { "streams": [
                  { "index": 0, "codec_name": "h264", "codec_type": "video", "width": 1280, "height": 720, "r_frame_rate": "24/1", "avg_frame_rate": "24/1" },
                  { "index": 1, "codec_name": "aac", "codec_type": "audio", "channels": 2 }{{pictures}} ],
                  "format": { "format_name": "matroska,webm", "duration": "600" } }
                """);
        }

        Video("movies/Labelled (2020)/Labelled (2020).mkv", Picture(2, "mjpeg", "Poster") + Picture(3, "png", "Backdrop") + Picture(4, "webp", "Logo"));
        Video("movies/Unlabelled (2021)/Unlabelled (2021).mkv", Picture(2, "bmp", "Something else"));
        Video("shows/Pictured Show/Season 1/Pictured Show S01E01.mkv", Picture(2, "gif", "Background"));
        OfflineLibraries.Write(root, "movies/Disc (2022)/VIDEO_TS/VIDEO_TS.IFO");
        OfflineLibraries.Write(root, "movies/Disc (2022)/VIDEO_TS/VTS_01_1.VOB");

        OfflineLibraries.DisableRemoteFetchers(_factory, "Embedded Image Extractor");
        await OfflineLibraries.AddAsync(_factory, client, "Embedded Streams Movies", "movies", Path.Combine(root, "movies"), imageFetchers: ["Embedded Image Extractor"]);
        await OfflineLibraries.AddAsync(_factory, client, "Embedded Streams Shows", "tvshows", Path.Combine(root, "shows"), imageFetchers: ["Embedded Image Extractor"]);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var items = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie,Episode&fields=Path", token))!["Items"]!.AsArray()
            .OfType<JsonObject>()
            .Where(i => i["Path"]?.GetValue<string>().StartsWith(root, StringComparison.Ordinal) == true)
            .OrderBy(i => i["Path"]!.GetValue<string>(), StringComparer.Ordinal);
        foreach (var item in items)
        {
            var images = JsonNode.Parse(await client.GetStringAsync($"/Items/{item["Id"]}/Images", token))!.AsArray()
                .OfType<JsonObject>()
                .Select(i => $"{i["ImageType"]} {Path.GetExtension(i["Path"]!.GetValue<string>())}")
                .Order(StringComparer.Ordinal);
            recorder.Note($"{item["Type"]} {item["Name"]} ({item["VideoType"]}): {string.Join(", ", images.DefaultIfEmpty("no images"))}");
        }

        recorder.Verify(Suite, "flow-embedded-image-streams");
    }

    private static byte[] Jpeg(int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(SKColors.SteelBlue);
        using var data = bitmap.Encode(SKEncodedImageFormat.Jpeg, 80);
        return data.ToArray();
    }
}
