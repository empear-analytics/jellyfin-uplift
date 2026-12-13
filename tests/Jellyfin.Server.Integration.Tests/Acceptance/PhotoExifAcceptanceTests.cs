using System;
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
/// What a photo's EXIF data sets on the photo: a photo with a title, camera, software, rating,
/// comment, date taken, exposure, focal length, aperture, shutter speed, ISO speed and position;
/// one whose shutter speed is stored signed, as cameras store it; one with an orientation stored
/// as top-left; one with only a date taken and no orientation or ISO speed; a photo whose format
/// carries no tags, measured from its pixels; titles, keywords and ratings from XMP, and a blank
/// title; and a title kept when the name is locked and the
/// photo is refreshed. Recorded: the fields of each photo.
/// </summary>
public sealed class PhotoExifAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "PhotoExif";
    private const string Fields = "fields=Path,Width,Height,Overview,Genres,Tags,ProductionYear,LockedFields&enableImages=false&enableUserData=false";

    private readonly AcceptanceApplicationFactory _factory;

    public PhotoExifAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task PhotoExif_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "photo-exif-" + Path.GetFileName(_factory.Root));
        var jpeg = Plain(SKEncodedImageFormat.Jpeg, 24, 12);

        var full = WithExif(
            jpeg,
            [Ascii(0x010E, "Harbour At Dawn"), Ascii(0x010F, "Edge Optics"), Ascii(0x0110, "Edge One"), Short(0x0112, 6), Ascii(0x0131, "Edge Darkroom 2"), Short(0x4746, 4)],
            [Rational(0x829A, (1, 250)), Rational(0x829D, (28, 10)), Short(0x8827, 400), Ascii(0x9003, "2024:05:06 07:08:09"), Rational(0x9201, (8, 1)), Rational(0x9202, (3, 1)), Rational(0x920A, (35, 1)), Comment("Boats in the fog")],
            [Ascii(0x0001, "N"), Rational(0x0002, (55, 1), (36, 1), (0, 1)), Ascii(0x0003, "E"), Rational(0x0004, (12, 1), (59, 1), (30, 1)), Byte(0x0005, 0), Rational(0x0006, (42, 1))]);
        OfflineLibraries.Write(root, "Exif/full.jpg", WithXmp(full, "Harbour Seen From The Pier", ["harbour", "fog"], 4));
        OfflineLibraries.Write(root, "Exif/signed-shutter.jpg", WithExif(
            jpeg,
            [Short(0x0112, 3)],
            [SRational(0x9201, 7, 1), Rational(0x9202, (4, 1))],
            null));
        OfflineLibraries.Write(root, "Exif/top-left.jpg", WithExif(jpeg, [Short(0x0112, 1), Ascii(0x010F, "Edge Optics")], [Short(0x8827, 100)], null));
        OfflineLibraries.Write(root, "Exif/date-only.jpg", WithExif(jpeg, [Ascii(0x0131, "Edge Scanner")], [Ascii(0x9003, "1999:12:31 23:59:58")], null));
        OfflineLibraries.Write(root, "Exif/titled.jpg", WithXmp(WithExif(jpeg, [Ascii(0x010E, "Description From The Camera")], [], null), "Title From The Camera", [], null));
        OfflineLibraries.Write(root, "Exif/blank-title.jpg", WithXmp(jpeg, "   ", ["only keyword"], 2));
        OfflineLibraries.Write(root, "Exif/untagged.webp", Plain(SKEncodedImageFormat.Webp, 20, 10));

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Photo Exif", "homevideos", root);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var photos = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Photo&{Fields}", token))!["Items"]!.AsArray()
            .Where(p => p!["Path"]!.GetValue<string>().StartsWith(root, StringComparison.Ordinal))
            .OrderBy(p => p!["Path"]!.GetValue<string>(), StringComparer.Ordinal)
            .ToList();
        recorder.Note($"photos: {photos.Count}");
        foreach (var photo in photos)
        {
            recorder.Note("-- " + Path.GetFileName(photo!["Path"]!.GetValue<string>()));
            await recorder.SendAsync(HttpMethod.Get, $"/Items/{photo["Id"]}?userId={user}");
        }

        recorder.Note("-- the name of the titled photo is locked, renamed and the photo refreshed");
        var titled = photos.First(p => p!["Path"]!.GetValue<string>().EndsWith("titled.jpg", StringComparison.Ordinal))!["Id"]!.GetValue<string>();
        var item = JsonNode.Parse(await client.GetStringAsync($"/Items/{titled}?userId={user}", token))!.AsObject();
        item["Name"] = "Name Chosen By Hand";
        item["LockedFields"] = new JsonArray("Name");
        await recorder.SendAsync(HttpMethod.Post, $"/Items/{titled}", item.ToJsonString());
        await _factory.WhileRefreshingAsync(async () => await recorder.SendAsync(HttpMethod.Post, $"/Items/{titled}/Refresh?metadataRefreshMode=FullRefresh&replaceAllMetadata=true"));
        var after = JsonNode.Parse(await client.GetStringAsync($"/Items/{titled}?userId={user}", token))!;
        recorder.Note($"after the refresh: name {after["Name"]}, locked [{string.Join(", ", after["LockedFields"]!.AsArray().Select(f => f!.GetValue<string>()))}]");

        recorder.Verify(Suite, "flow-photo-exif");
    }

    internal static byte[] Plain(SKEncodedImageFormat format, int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(SKColors.Teal);
        using var data = bitmap.Encode(format, 90);
        return data.ToArray();
    }

    internal static Entry Ascii(ushort tag, string value)
    {
        var bytes = Encoding.ASCII.GetBytes(value + "\0");
        return new(tag, 2, (uint)bytes.Length, bytes);
    }

    internal static Entry Comment(string value)
    {
        var bytes = "ASCII\0\0\0"u8.ToArray().Concat(Encoding.ASCII.GetBytes(value)).ToArray();
        return new(0x9286, 7, (uint)bytes.Length, bytes);
    }

    internal static Entry Byte(ushort tag, byte value) => new(tag, 1, 1, [value]);

    internal static Entry Short(ushort tag, ushort value) => new(tag, 3, 1, BitConverter.GetBytes(value));

    internal static Entry Rational(ushort tag, params (uint Numerator, uint Denominator)[] values)
        => new(tag, 5, (uint)values.Length, values.SelectMany(v => BitConverter.GetBytes(v.Numerator).Concat(BitConverter.GetBytes(v.Denominator))).ToArray());

    internal static Entry SRational(ushort tag, int numerator, int denominator)
        => new(tag, 10, 1, BitConverter.GetBytes(numerator).Concat(BitConverter.GetBytes(denominator)).ToArray());

    /// <summary>
    /// Puts an EXIF segment right after the start of a JPEG: the main directory, the EXIF
    /// directory and, when given, the GPS directory, little-endian.
    /// </summary>
    internal static byte[] WithExif(byte[] jpeg, Entry[] main, Entry[] exif, Entry[]? gps)
    {
        static int Size(int count) => 2 + (12 * count) + 4;

        var mainCount = main.Length + 1 + (gps is null ? 0 : 1);
        var exifOffset = 8 + Size(mainCount);
        var gpsOffset = exifOffset + Size(exif.Length);
        var dataOffset = gpsOffset + (gps is null ? 0 : Size(gps.Length));

        var withPointers = main.Append(new Entry(0x8769, 4, 1, BitConverter.GetBytes((uint)exifOffset)));
        if (gps is not null)
        {
            withPointers = withPointers.Append(new Entry(0x8825, 4, 1, BitConverter.GetBytes((uint)gpsOffset)));
        }

        using var tiff = new MemoryStream();
        using var writer = new BinaryWriter(tiff);
        using var data = new MemoryStream();
        writer.Write("II"u8);
        writer.Write((ushort)42);
        writer.Write(8u);
        foreach (var directory in new[] { withPointers.ToArray(), exif, gps ?? [] }.Where((d, i) => i < 2 || gps is not null))
        {
            writer.Write((ushort)directory.Length);
            foreach (var entry in directory.OrderBy(e => e.Tag))
            {
                writer.Write(entry.Tag);
                writer.Write(entry.Type);
                writer.Write(entry.Count);
                if (entry.Value.Length <= 4)
                {
                    writer.Write(entry.Value);
                    writer.Write(new byte[4 - entry.Value.Length]);
                }
                else
                {
                    writer.Write((uint)(dataOffset + data.Length));
                    data.Write(entry.Value);
                }
            }

            writer.Write(0u);
        }

        writer.Write(data.ToArray());
        writer.Flush();

        var payload = "Exif\0\0"u8.ToArray().Concat(tiff.ToArray()).ToArray();
        var length = payload.Length + 2;
        var segment = new byte[] { 0xFF, 0xE1, (byte)(length >> 8), (byte)(length & 0xFF) }.Concat(payload);
        return jpeg.Take(2).Concat(segment).Concat(jpeg.Skip(2)).ToArray();
    }

    /// <summary>
    /// Puts an XMP segment right after the start of a JPEG, with a title, keywords and a rating.
    /// </summary>
    internal static byte[] WithXmp(byte[] jpeg, string title, string[] keywords, int? rating)
    {
        var subject = keywords.Length == 0 ? string.Empty : "<dc:subject><rdf:Bag>" + string.Concat(keywords.Select(k => $"<rdf:li>{k}</rdf:li>")) + "</rdf:Bag></dc:subject>";
        var rated = rating is null ? string.Empty : $" xmp:Rating=\"{rating}\"";
        var packet = "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\">"
            + $"<rdf:Description rdf:about=\"\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\" xmlns:xmp=\"http://ns.adobe.com/xap/1.0/\"{rated}>"
            + $"<dc:title><rdf:Alt><rdf:li xml:lang=\"x-default\">{title}</rdf:li></rdf:Alt></dc:title>{subject}"
            + "</rdf:Description></rdf:RDF></x:xmpmeta>";
        var payload = Encoding.ASCII.GetBytes("http://ns.adobe.com/xap/1.0/\0").Concat(Encoding.UTF8.GetBytes(packet)).ToArray();
        var length = payload.Length + 2;
        var segment = new byte[] { 0xFF, 0xE1, (byte)(length >> 8), (byte)(length & 0xFF) }.Concat(payload);
        return jpeg.Take(2).Concat(segment).Concat(jpeg.Skip(2)).ToArray();
    }

    internal sealed record Entry(ushort Tag, ushort Type, uint Count, byte[] Value);
}
