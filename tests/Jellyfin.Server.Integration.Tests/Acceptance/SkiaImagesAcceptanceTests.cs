using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using SkiaSharp;
using Xunit;
using static Jellyfin.Server.Integration.Tests.Acceptance.PhotoExifAcceptanceTests;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Pictures that are awkward to draw: the poster of a movie whose folder name has an accent, a
/// grey-scale poster, a poster cut off half way, a poster that is no picture at all, and a GIF poster
/// with two frames; and a photo turned by its EXIF data. Each is asked for as stored and drawn
/// smaller. Recorded: what comes back each time, and the aspect ratio the server reports.
/// </summary>
public sealed class SkiaImagesAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "SkiaImages";

    // A one by one GIF with two frames.
    private static readonly byte[] _twoFrameGif =
    [
        0x47, 0x49, 0x46, 0x38, 0x39, 0x61, 0x01, 0x00, 0x01, 0x00, 0x80, 0x00, 0x00, 0xFF, 0xFF, 0xFF, 0x00, 0x00, 0x00,
        0x21, 0xF9, 0x04, 0x00, 0x0A, 0x00, 0x00, 0x00, 0x2C, 0x00, 0x00, 0x00, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00, 0x02, 0x02, 0x44, 0x01, 0x00,
        0x21, 0xF9, 0x04, 0x00, 0x0A, 0x00, 0x00, 0x00, 0x2C, 0x00, 0x00, 0x00, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00, 0x02, 0x02, 0x4C, 0x01, 0x00,
        0x3B
    ];

    private readonly AcceptanceApplicationFactory _factory;

    public SkiaImagesAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task SkiaImages_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "skia-images-" + Path.GetFileName(_factory.Root));

        static byte[] Picture(SKColorType type, SKColor color, int width, int height)
        {
            using var bitmap = new SKBitmap(new SKImageInfo(width, height, type, SKAlphaType.Opaque));
            bitmap.Erase(color);
            using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            return data.ToArray();
        }

        var colour = Picture(SKColorType.Rgba8888, SKColors.Orange, 40, 60);
        OfflineLibraries.Write(root, "movies/Café Crème (2020)/Café Crème (2020).mkv");
        OfflineLibraries.Write(root, "movies/Café Crème (2020)/poster.png", colour);
        OfflineLibraries.Write(root, "movies/Grey (2021)/Grey (2021).mkv");
        OfflineLibraries.Write(root, "movies/Grey (2021)/poster.png", Picture(SKColorType.Gray8, SKColors.Gray, 40, 60));
        OfflineLibraries.Write(root, "movies/Cut Off (2022)/Cut Off (2022).mkv");
        OfflineLibraries.Write(root, "movies/Cut Off (2022)/poster.png", colour[..(colour.Length / 2)]);
        OfflineLibraries.Write(root, "movies/Not A Picture (2023)/Not A Picture (2023).mkv");
        OfflineLibraries.Write(root, "movies/Not A Picture (2023)/poster.jpg", "this is no picture at all");
        OfflineLibraries.Write(root, "movies/Two Frames (2024)/Two Frames (2024).mkv");
        OfflineLibraries.Write(root, "movies/Two Frames (2024)/poster.gif", _twoFrameGif);
        OfflineLibraries.Write(root, "photos/turned.jpg", WithExif(Plain(SKEncodedImageFormat.Jpeg, 30, 10), [Short(0x0112, 6)], [], null));

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Skia Movies", "movies", Path.Combine(root, "movies"));
        await OfflineLibraries.AddAsync(_factory, client, "Skia Photos", "homevideos", Path.Combine(root, "photos"));
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var items = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie,Photo&fields=Path,PrimaryImageAspectRatio", token))!["Items"]!.AsArray()
            .Where(i => i!["Path"]!.GetValue<string>().StartsWith(root, StringComparison.Ordinal))
            .OrderBy(i => i!["Name"]!.GetValue<string>(), StringComparer.Ordinal)
            .ToList();
        foreach (var item in items)
        {
            recorder.Note($"-- {item!["Name"]}: primary image {(item["ImageTags"]?["Primary"] is null ? "none" : "listed")}, aspect ratio {item["PrimaryImageAspectRatio"]?.ToString() ?? "-"}");
            foreach (var query in new[] { string.Empty, "?maxWidth=20", "?width=10&height=10&format=Png" })
            {
                using var response = await client.GetAsync(new Uri($"/Items/{item["Id"]}/Images/Primary{query}", UriKind.Relative), token);
                var bytes = await response.Content.ReadAsByteArrayAsync(token);
                string shown;
                if (!response.IsSuccessStatusCode)
                {
                    shown = ((int)response.StatusCode).ToString(System.Globalization.CultureInfo.InvariantCulture);
                }
                else
                {
                    using var codec = SKCodec.Create(new SKMemoryStream(bytes));
                    shown = codec is null
                        ? $"{response.Content.Headers.ContentType?.MediaType}, {bytes.Length} bytes that do not decode"
                        : $"{response.Content.Headers.ContentType?.MediaType}, {codec.Info.Width}x{codec.Info.Height} {codec.EncodedFormat}, {codec.FrameCount} frame(s)";
                }

                recorder.Note($"  {(query.Length == 0 ? "(as stored)" : query)}: {shown}");
            }
        }

        recorder.Verify(Suite, "flow-skia-images");
    }
}
