using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using SkiaSharp;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// The format of the cover taken from a comic archive: a cover named for each kind of picture
/// the archive reader knows (JPEG with both endings, PNG, WebP, BMP and GIF), the first picture by
/// name when none is called cover, a picture whose ending is in capitals, and an archive whose only
/// picture is of a kind the reader does not know. Recorded: for each comic, the type the server
/// gives its cover in.
/// </summary>
public sealed class ComicCoversAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "ComicCovers";
    private const string Covers = "Comic Book Archive Cover Extractor";

    // A GIF of one pixel, and a BMP of one pixel: the drawing library writes neither.
    private static readonly byte[] _gif = Convert.FromBase64String("R0lGODlhAQABAIAAAP///wAAACH5BAEAAAAALAAAAAABAAEAAAICRAEAOw==");
    private static readonly byte[] _bmp = Convert.FromBase64String("Qk06AAAAAAAAADYAAAAoAAAAAQAAAAEAAAABABgAAAAAAAQAAAATCwAAEwsAAAAAAAAAAAAAAID/AA==");

    private readonly AcceptanceApplicationFactory _factory;

    public ComicCoversAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ComicCovers_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "comic-covers-" + Path.GetFileName(_factory.Root));
        var png = Encode(SKEncodedImageFormat.Png);
        var jpeg = Encode(SKEncodedImageFormat.Jpeg);
        var webp = Encode(SKEncodedImageFormat.Webp);

        OfflineLibraries.Write(root, "Covers/Jpeg Ending.cbz", Zip(("page01.png", png), ("cover.jpeg", jpeg)));
        OfflineLibraries.Write(root, "Covers/Jpg Ending.cbz", Zip(("page01.png", png), ("cover.jpg", jpeg)));
        OfflineLibraries.Write(root, "Covers/Png Cover.cbz", Zip(("page01.jpg", jpeg), ("cover.png", png)));
        OfflineLibraries.Write(root, "Covers/Webp Cover.cbz", Zip(("page01.png", png), ("cover.webp", webp)));
        OfflineLibraries.Write(root, "Covers/Bmp Cover.cbz", Zip(("page01.png", png), ("cover.bmp", _bmp)));
        OfflineLibraries.Write(root, "Covers/Gif Cover.cbz", Zip(("page01.png", png), ("cover.gif", _gif)));
        OfflineLibraries.Write(root, "Covers/First Webp.cbz", Zip(("b-page.png", png), ("a-page.webp", webp)));
        OfflineLibraries.Write(root, "Covers/First Gif In Capitals.cbz", Zip(("z-page.png", png), ("A-PAGE.GIF", _gif)));
        OfflineLibraries.Write(root, "Covers/Only Tiff.cbz", Zip(("page.tif", png), ("notes.txt", "no cover"u8.ToArray())));

        OfflineLibraries.DisableRemoteFetchers(_factory, Covers);
        await OfflineLibraries.AddAsync(_factory, client, "Comic Covers", "books", root, imageFetchers: [Covers]);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var books = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Book&fields=Path&enableImages=true", token))!["Items"]!.AsArray()
            .OrderBy(b => b!["Path"]!.GetValue<string>(), StringComparer.Ordinal)
            .ToList();
        recorder.Note($"comics: {books.Count}");
        foreach (var book in books)
        {
            var name = Path.GetFileName(book!["Path"]!.GetValue<string>());
            if (book["ImageTags"]?["Primary"] is null)
            {
                recorder.Note($"{name}: no cover");
                continue;
            }

            using var cover = await client.GetAsync(new Uri($"/Items/{book["Id"]}/Images/Primary", UriKind.Relative), token);
            recorder.Note($"{name}: {(int)cover.StatusCode} {cover.Content.Headers.ContentType?.MediaType}");
        }

        recorder.Verify(Suite, "flow-comic-covers");
    }

    private static byte[] Encode(SKEncodedImageFormat format)
    {
        using var bitmap = new SKBitmap(4, 6);
        bitmap.Erase(SKColors.Orange);
        using var data = bitmap.Encode(format, 90);
        return data.ToArray();
    }

    private static byte[] Zip(params (string Name, byte[] Body)[] entries)
    {
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, true))
        {
            foreach (var (name, body) in entries)
            {
                using var stream = zip.CreateEntry(name).Open();
                stream.Write(body);
            }
        }

        return memory.ToArray();
    }
}
