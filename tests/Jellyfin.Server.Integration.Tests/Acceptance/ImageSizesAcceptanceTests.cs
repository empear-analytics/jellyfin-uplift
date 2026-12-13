using System;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using SkiaSharp;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// When the server sends an image as it was stored and when it draws it anew: a 40 by 30 PNG asked
/// for with no options; with a width, a height, a largest width and a largest height that it meets
/// and that it does not; with a size to fill larger and smaller than it; with a lower quality; with
/// blur, an unplayed count, a played percentage, a background colour or a foreground layer; and in
/// another format. Recorded: for each request, whether the stored file came back unchanged, or else
/// the size and format of what came back.
/// </summary>
public sealed class ImageSizesAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "ImageSizes";

    private readonly AcceptanceApplicationFactory _factory;

    public ImageSizesAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ImageSizes_MatchRecording()
    {
        var library = await AcceptanceLibrary.GetAsync(_factory);
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var item = library.Movies[0].Id.ToString("N");

        byte[] png;
        using (var bitmap = new SKBitmap(40, 30))
        {
            bitmap.Erase(SKColors.Goldenrod);
            using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            png = data.ToArray();
        }

        await recorder.SendAsync(HttpMethod.Post, $"/Items/{item}/Images/Primary", Convert.ToBase64String(png), "image/png");
        var stored = await client.GetByteArrayAsync(new Uri($"/Items/{item}/Images/Primary", UriKind.Relative), token);
        recorder.Note($"the stored image is the uploaded one: {stored.SequenceEqual(png)}");

        foreach (var query in new[]
        {
            string.Empty,
            "width=40", "width=20",
            "height=30", "height=10",
            "maxWidth=100", "maxWidth=20",
            "maxHeight=100", "maxHeight=10",
            "width=40&height=30&maxWidth=40&maxHeight=30",
            "fillWidth=100&fillHeight=100", "fillWidth=20&fillHeight=20", "fillWidth=100&fillHeight=10",
            "quality=50", "quality=95",
            "blur=5", "unplayedCount=3", "percentPlayed=50",
            "backgroundColor=ff0000", "foregroundLayer=x",
            "format=Jpg", "format=Png", "format=Webp&width=40",
        })
        {
            using var response = await client.GetAsync(new Uri($"/Items/{item}/Images/Primary" + (query.Length == 0 ? string.Empty : "?" + query), UriKind.Relative), token);
            var bytes = await response.Content.ReadAsByteArrayAsync(token);
            string shown;
            if (!response.IsSuccessStatusCode)
            {
                shown = ((int)response.StatusCode).ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
            else if (bytes.SequenceEqual(png))
            {
                shown = "the stored file";
            }
            else
            {
                using var codec = SKCodec.Create(new SKMemoryStream(bytes));
                shown = codec is null ? $"{bytes.Length} unreadable bytes" : $"drawn anew, {codec.Info.Width}x{codec.Info.Height} {codec.EncodedFormat}";
            }

            recorder.Note($"{(query.Length == 0 ? "(no options)" : query)}: {response.Content.Headers.ContentType?.MediaType}, {shown}");
        }

        recorder.Verify(Suite, "flow-image-sizes");
    }
}
