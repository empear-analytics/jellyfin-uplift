using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using SkiaSharp;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Acceptance tests for a photo library: photos with each EXIF orientation are measured and
/// served upright, camera details are read, and albums nest.
/// </summary>
/// <remarks>
/// A class of its own, with a photo library of its own. Each photo has four coloured quarters,
/// so the recording names the colour at each corner of what the server sends back, which shows
/// how it was turned. Set JELLYFIN_ACCEPTANCE_RECORD=1 to (re)record.
/// </remarks>
[TestCaseOrderer(typeof(OrdinalTestCaseOrderer))]
public sealed class PhotoAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "Photos";

    private readonly AcceptanceApplicationFactory _factory;

    public PhotoAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Photos_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", TestContext.Current.CancellationToken))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "photos-" + Path.GetFileName(_factory.Root));

        var jpeg = Quarters(SKEncodedImageFormat.Jpeg);
        for (ushort orientation = 1; orientation <= 8; orientation++)
        {
            OfflineLibraries.Write(root, $"Album A/orientation-{orientation}.jpg", WithExif(jpeg, orientation, orientation == 6 ? "Acme" : null, orientation == 6 ? "Acme Camera 6" : null));
        }

        OfflineLibraries.Write(root, "Album A/no-exif.jpg", jpeg);
        OfflineLibraries.Write(root, "Album A/plain.png", Quarters(SKEncodedImageFormat.Png));
        OfflineLibraries.Write(root, "Album B/Inner/deep.jpg", WithExif(jpeg, 3, null, null));
        OfflineLibraries.Write(root, "Album B/broken.jpg", "not really a jpeg");
        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Photo Library", "homevideos", root);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var items = await recorder.SendAsync(HttpMethod.Get, $"/Items?userId={user}&recursive=true&includeItemTypes=Photo,PhotoAlbum&fields=Path,Width,Height&enableImages=false", unordered: true);
        var photos = (JsonNode.Parse(items)!["Items"] as JsonArray ?? []).OfType<JsonObject>()
            .Where(i => i["Type"]!.GetValue<string>() == "Photo")
            .OrderBy(i => i["Path"]!.GetValue<string>(), StringComparer.Ordinal)
            .ToList();

        recorder.Note("-- served images (size; colours at top-left, top-right, bottom-left, bottom-right)");
        foreach (var photo in photos)
        {
            var name = Path.GetFileName(photo["Path"]!.GetValue<string>());
            using var response = await client.GetAsync(new Uri($"/Items/{photo["Id"]}/Images/Primary?format=Png&maxWidth=16", UriKind.Relative), TestContext.Current.CancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                recorder.Note($"{name}: {(int)response.StatusCode}");
                continue;
            }

            var bytes = await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken);
            using var codec = SKCodec.Create(new SKMemoryStream(bytes));
            using var bitmap = codec is null ? null : SKBitmap.Decode(codec);
            recorder.Note(bitmap is null ? $"{name}: not an image ({response.Content.Headers.ContentType})" : $"{name}: {bitmap.Width}x{bitmap.Height} {Describe(bitmap)}");
        }

        var six = photos.First(p => p["Path"]!.GetValue<string>().EndsWith("orientation-6.jpg", StringComparison.Ordinal));
        await recorder.SendAsync(HttpMethod.Get, $"/Items/{six["Id"]}?userId={user}");
        await recorder.SendAsync(HttpMethod.Get, $"/Items/{six["Id"]}/Images/Primary?format=Jpg&maxHeight=8");
        await recorder.SendAsync(HttpMethod.Get, $"/Items/{six["Id"]}/Images/Primary?format=Webp&width=8&height=8");
        await recorder.SendAsync(HttpMethod.Get, $"/Items/{six["Id"]}/Images/Primary");

        recorder.Verify(Suite, "flow-photos");
    }

    /// <summary>
    /// Makes a 16 by 8 image whose quarters are red (top left), green (top right), blue (bottom
    /// left) and white (bottom right).
    /// </summary>
    private static byte[] Quarters(SKEncodedImageFormat format)
    {
        using var bitmap = new SKBitmap(16, 8);
        for (var x = 0; x < 16; x++)
        {
            for (var y = 0; y < 8; y++)
            {
                bitmap.SetPixel(x, y, (x < 8, y < 4) switch
                {
                    (true, true) => SKColors.Red,
                    (false, true) => SKColors.Lime,
                    (true, false) => SKColors.Blue,
                    _ => SKColors.White
                });
            }
        }

        using var data = bitmap.Encode(format, 100);
        return data.ToArray();
    }

    private static string Describe(SKBitmap bitmap)
    {
        string Name(int x, int y)
        {
            var c = bitmap.GetPixel(x, y);
            return (c.Red > 128, c.Green > 128, c.Blue > 128) switch
            {
                (true, false, false) => "red",
                (false, true, false) => "green",
                (false, false, true) => "blue",
                (true, true, true) => "white",
                _ => "other"
            };
        }

        int w = bitmap.Width - 1, h = bitmap.Height - 1;
        return $"{Name(0, 0)} {Name(w, 0)} {Name(0, h)} {Name(w, h)}";
    }

    /// <summary>
    /// Puts an EXIF block with an orientation, and a camera make and model if given, right after
    /// the start of a JPEG.
    /// </summary>
    private static byte[] WithExif(byte[] jpeg, ushort orientation, string? make, string? model)
    {
        var entries = new List<(ushort Tag, ushort Type, byte[] Value)>();
        if (make is not null)
        {
            entries.Add((0x010F, 2, Encoding.ASCII.GetBytes(make + "\0")));
        }

        if (model is not null)
        {
            entries.Add((0x0110, 2, Encoding.ASCII.GetBytes(model + "\0")));
        }

        entries.Add((0x0112, 3, BitConverter.GetBytes(orientation)));

        using var tiff = new MemoryStream();
        using var writer = new BinaryWriter(tiff);
        writer.Write("II"u8);
        writer.Write((ushort)42);
        writer.Write(8u);
        writer.Write((ushort)entries.Count);
        var dataOffset = 8 + 2 + (12 * entries.Count) + 4;
        var data = new MemoryStream();
        foreach (var (tag, type, value) in entries)
        {
            writer.Write(tag);
            writer.Write(type);
            writer.Write((uint)(type == 3 ? 1 : value.Length));
            if (value.Length <= 4)
            {
                writer.Write(value);
                writer.Write(new byte[4 - value.Length]);
            }
            else
            {
                writer.Write((uint)(dataOffset + data.Length));
                data.Write(value);
            }
        }

        writer.Write(0u);
        writer.Write(data.ToArray());
        writer.Flush();

        var payload = "Exif\0\0"u8.ToArray().Concat(tiff.ToArray()).ToArray();
        var length = payload.Length + 2;
        var segment = new byte[] { 0xFF, 0xE1, (byte)(length >> 8), (byte)(length & 0xFF) }.Concat(payload);
        return jpeg.Take(2).Concat(segment).Concat(jpeg.Skip(2)).ToArray();
    }
}
