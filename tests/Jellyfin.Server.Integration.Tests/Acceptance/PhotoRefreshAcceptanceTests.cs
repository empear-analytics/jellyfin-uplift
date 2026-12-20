using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using SkiaSharp;
using Xunit;
using static Jellyfin.Server.Integration.Tests.Acceptance.PhotoExifAcceptanceTests;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// A photo whose camera settings change on disk: first with an aperture value of 4.5, a shutter
/// speed value of 9.5 (stored unsigned), a turned picture and an ISO speed of 800; then written
/// again with a plain picture and no ISO speed, and refreshed; then written with no EXIF data at all
/// and refreshed. Beside it, a photo whose aperture and shutter speed have a denominator of 3.
/// Recorded: what the server reports of each, each time.
/// </summary>
public sealed class PhotoRefreshAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "PhotoRefresh";

    private readonly AcceptanceApplicationFactory _factory;

    public PhotoRefreshAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task PhotoRefresh_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "photo-refresh-" + Path.GetFileName(_factory.Root));
        var jpeg = Plain(SKEncodedImageFormat.Jpeg, 24, 12);
        var changing = Path.Combine(root, "Shots", "changing.jpg");

        OfflineLibraries.Write(root, "Shots/changing.jpg", WithExif(
            jpeg,
            [Short(0x0112, 6), Ascii(0x010F, "Edge Optics")],
            [Rational(0x9202, (45, 10)), Rational(0x9201, (95, 10)), Short(0x8827, 800)],
            null));
        OfflineLibraries.Write(root, "Shots/thirds.jpg", WithExif(
            jpeg,
            [Ascii(0x010F, "Edge Optics")],
            [Rational(0x9202, (10, 3)), Rational(0x9201, (20, 3))],
            null));

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Photo Refresh", "homevideos", root);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var photos = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Photo&fields=Path&enableImages=false", token))!["Items"]!.AsArray()
            .Where(p => p!["Path"]!.GetValue<string>().StartsWith(root, StringComparison.Ordinal))
            .ToDictionary(p => Path.GetFileName(p!["Path"]!.GetValue<string>()), p => p!["Id"]!.GetValue<string>());
        recorder.Note($"photos: {string.Join(", ", photos.Keys.Order(StringComparer.Ordinal))}");

        async Task ShowAsync(string name)
        {
            var item = JsonNode.Parse(await client.GetStringAsync($"/Items/{photos[name]}?userId={user}", token))!;
            string Field(string field) => item[field]?.ToJsonString() ?? "-";
            recorder.Note($"{name}: aperture {Field("Aperture")}, shutter speed {Field("ShutterSpeed")}, orientation {Field("ImageOrientation")}, ISO {Field("IsoSpeedRating")}, camera {Field("CameraMake")}, size {Field("Width")}x{Field("Height")}");
        }

        async Task RefreshAsync()
        {
            File.SetLastWriteTimeUtc(changing, File.GetLastWriteTimeUtc(changing).AddMinutes(5));
            await _factory.WhileRefreshingAsync(async () => await recorder.SendAsync(HttpMethod.Post, $"/Items/{photos["changing.jpg"]}/Refresh?metadataRefreshMode=FullRefresh&replaceAllMetadata=true"));
        }

        recorder.Note("-- as first scanned");
        await ShowAsync("changing.jpg");
        await ShowAsync("thirds.jpg");

        recorder.Note("-- changing.jpg written again with a plain picture and no ISO speed, and refreshed");
        await File.WriteAllBytesAsync(changing, WithExif(jpeg, [Short(0x0112, 1), Ascii(0x010F, "Edge Optics")], [Rational(0x9202, (45, 10))], null), token);
        await RefreshAsync();
        await ShowAsync("changing.jpg");

        recorder.Note("-- changing.jpg written again with no EXIF data, and refreshed");
        await File.WriteAllBytesAsync(changing, jpeg, token);
        await RefreshAsync();
        await ShowAsync("changing.jpg");

        recorder.Verify(Suite, "flow-photo-refresh");
    }
}
