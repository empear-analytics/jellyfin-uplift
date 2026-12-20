using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Which cover a book library takes from an EPUB: a manifest item marked as the cover image, an
/// item with the id "cover", an item with the id "*cover-image", a cover meta naming a file under
/// Images or a manifest id, a cover meta without content, a cover of a type that is not an image,
/// a cover that is missing from the archive, and no cover; and the people of an EPUB whose
/// creators have the roles arranger, artist, lyricist, composer and other.
/// </summary>
public sealed class EpubCoversAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "EpubCovers";

    private const string Png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==";

    private const string Container = """
        <?xml version="1.0"?>
        <container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
          <rootfiles><rootfile full-path="OEBPS/content.opf" media-type="application/oebps-package+xml"/></rootfiles>
        </container>
        """;

    private readonly AcceptanceApplicationFactory _factory;

    public EpubCoversAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task EpubCovers_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "epubcovers-" + Path.GetFileName(_factory.Root));
        var png = Convert.FromBase64String(Png);

        var books = new (string Name, string Metadata, string Manifest, string[] Images)[]
        {
            ("Cover Property", string.Empty, """<item id="c" href="art/front.png" media-type="image/png" properties="cover-image"/>""", ["OEBPS/art/front.png"]),
            ("Cover Id", string.Empty, """<item id="cover" href="art/front.png" media-type="image/*"/>""", ["OEBPS/art/front.png"]),
            ("Cover Image Id", string.Empty, """<item id="*cover-image" href="art/front.png" media-type="image/png"/>""", ["OEBPS/art/front.png"]),
            ("Meta Images File", """<meta name="cover" content="front.png"/>""", """<item id="pic" href="Images/front.png" media-type="image/png"/>""", ["OEBPS/Images/front.png"]),
            ("Meta Manifest Id", """<meta name="cover" content="pic"/>""", """<item id="pic" href="art/front.png" media-type="image/png"/>""", ["OEBPS/art/front.png"]),
            ("Meta Unknown Id", """<meta name="cover" content="nosuch"/>""", """<item id="pic" href="art/front.png" media-type="image/png"/>""", ["OEBPS/art/front.png"]),
            ("Meta Without Content", """<meta name="cover"/>""", """<item id="pic" href="art/front.png" media-type="image/png"/>""", ["OEBPS/art/front.png"]),
            ("Not An Image", string.Empty, """<item id="c" href="text/front.xhtml" media-type="application/xhtml+xml" properties="cover-image"/>""", ["OEBPS/text/front.xhtml"]),
            ("Missing Cover File", string.Empty, """<item id="c" href="art/gone.png" media-type="image/png" properties="cover-image"/>""", []),
            ("No Cover", string.Empty, """<item id="text" href="text/one.xhtml" media-type="application/xhtml+xml"/>""", []),
            ("Many Roles", """
                <dc:creator opf:role="arr">Arranger Person</dc:creator>
                <dc:creator opf:role="art">Artist Person</dc:creator>
                <dc:creator opf:role="lyr">Lyricist Person</dc:creator>
                <dc:creator opf:role="mus">Composer Person</dc:creator>
                <dc:creator opf:role="oth">Other Person</dc:creator>
                <dc:creator opf:role="trl">Translator Person</dc:creator>
                <dc:creator opf:role="nrt">Narrator Person</dc:creator>
                <meta name="calibre:series" content="Role Series"/>
                <meta name="calibre:series_index" content="4"/>
                """, string.Empty, []),
        };

        foreach (var (name, metadata, manifest, images) in books)
        {
            var opf = $"""
                <?xml version="1.0" encoding="utf-8"?>
                <package xmlns="http://www.idpf.org/2007/opf" version="2.0" unique-identifier="id">
                  <metadata xmlns:dc="http://purl.org/dc/elements/1.1/" xmlns:opf="http://www.idpf.org/2007/opf">
                    <dc:identifier id="id">urn:uuid:epub-covers-{name.Replace(' ', '-')}</dc:identifier>
                    <dc:title>{name}</dc:title>
                    {metadata}
                  </metadata>
                  <manifest>{manifest}</manifest>
                </package>
                """;
            var entries = new[] { ("mimetype", Encoding.UTF8.GetBytes("application/epub+zip")), ("META-INF/container.xml", Encoding.UTF8.GetBytes(Container)), ("OEBPS/content.opf", Encoding.UTF8.GetBytes(opf)) }
                .Concat(images.Select(i => (i, i.EndsWith(".png", StringComparison.Ordinal) ? png : Encoding.UTF8.GetBytes("<html/>"))));
            OfflineLibraries.Write(root, $"{name}/{name}.epub", Epub(entries));
        }

        OfflineLibraries.DisableRemoteFetchers(_factory, "EPUB Metadata");
        await OfflineLibraries.AddAsync(_factory, client, "Epub Covers", "books", root, imageFetchers: ["EPUB Metadata"]);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var found = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Book&fields=Path,People,SeriesName&enableImages=true", token))!["Items"]!.AsArray()
            .OfType<JsonObject>()
            .Where(b => b["Path"]?.GetValue<string>().StartsWith(root, StringComparison.Ordinal) == true)
            .OrderBy(b => b["Name"]!.GetValue<string>(), StringComparer.Ordinal)
            .ToList();
        foreach (var book in found)
        {
            var images = JsonNode.Parse(await client.GetStringAsync($"/Items/{book["Id"]}/Images", token))!.AsArray()
                .Select(i => $"{i!["ImageType"]} {i["Width"]}x{i["Height"]}");
            var people = (book["People"] as JsonArray ?? []).Select(p => $"{p!["Name"]} ({p["Type"]})");
            recorder.Note($"{book["Name"]}: images [{string.Join(", ", images)}], series \"{book["SeriesName"]?.ToString() ?? "-"}\", number {book["IndexNumber"]?.ToString() ?? "-"}, people [{string.Join(", ", people)}]");
        }

        recorder.Verify(Suite, "flow-epub-covers");
    }

    private static byte[] Epub(System.Collections.Generic.IEnumerable<(string Name, byte[] Body)> entries)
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
