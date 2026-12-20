using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Acceptance tests for the metadata of books: a Calibre metadata.opf, an OPF file named after
/// its book, and an EPUB whose own package document names the titles, the author and the cover.
/// </summary>
/// <remarks>
/// A class of its own, with a book library of its own and no remote fetcher. Set
/// JELLYFIN_ACCEPTANCE_RECORD=1 to (re)record.
/// </remarks>
[TestCaseOrderer(typeof(OrdinalTestCaseOrderer))]
public sealed class BookMetadataAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "BookMetadata";

    private const string Png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==";

    private const string CalibreOpf = """
        <?xml version='1.0' encoding='utf-8'?>
        <package xmlns="http://www.idpf.org/2007/opf" unique-identifier="uuid_id" version="2.0">
          <metadata xmlns:dc="http://purl.org/dc/elements/1.1/" xmlns:opf="http://www.idpf.org/2007/opf">
            <dc:identifier opf:scheme="ISBN">9780000000001</dc:identifier>
            <dc:identifier opf:scheme="AMAZON">B000000001</dc:identifier>
            <dc:identifier opf:scheme="GOOGLE">gb0001</dc:identifier>
            <dc:title>Book One</dc:title>
            <dc:creator opf:file-as="Writer, Wanda" opf:role="aut">Writer, Wanda</dc:creator>
            <dc:creator opf:role="ill">I.M.Painter</dc:creator>
            <dc:creator opf:role="edt">Itor, Ed; Co Editor</dc:creator>
            <dc:creator opf:role="trl">Trans Lator</dc:creator>
            <dc:creator opf:role="nrt">Nar Rator</dc:creator>
            <dc:creator opf:role="xyz">Odd Role</dc:creator>
            <dc:creator>No Role</dc:creator>
            <dc:publisher>Acceptance Press</dc:publisher>
            <dc:date>2001-02-03</dc:date>
            <dc:description>&lt;p&gt;A book with a Calibre metadata.opf.&lt;/p&gt;</dc:description>
            <dc:language>eng</dc:language>
            <dc:subject>Fantasy / Adventure</dc:subject>
            <dc:subject>Science Fiction; Space &amp; Time</dc:subject>
            <meta name="calibre:series" content="The Series"/>
            <meta name="calibre:series_index" content="2"/>
            <meta name="calibre:rating" content="8"/>
            <meta name="calibre:title_sort" content="One, Book"/>
            <meta name="cover" content="cover"/>
          </metadata>
          <manifest>
            <item id="cover" href="cover.png" media-type="image/png"/>
          </manifest>
        </package>
        """;

    private const string NamedOpf = """
        <?xml version="1.0" encoding="utf-8"?>
        <package xmlns="http://www.idpf.org/2007/opf" version="2.0">
          <metadata xmlns:dc="http://purl.org/dc/elements/1.1/" xmlns:opf="http://www.idpf.org/2007/opf">
            <dc:title>Book Two, From Its Own OPF</dc:title>
            <dc:creator opf:role="aut">Solo Author</dc:creator>
            <dc:date>not a date</dc:date>
            <dc:language>sv</dc:language>
            <meta name="calibre:series_index" content="not a number"/>
          </metadata>
        </package>
        """;

    private const string EpubOpf = """
        <?xml version="1.0" encoding="utf-8"?>
        <package xmlns="http://www.idpf.org/2007/opf" version="3.0" unique-identifier="id">
          <metadata xmlns:dc="http://purl.org/dc/elements/1.1/">
            <dc:identifier id="id">urn:uuid:00000000-0000-4000-8000-00000000e9b3</dc:identifier>
            <dc:title id="t2">A Subtitle</dc:title>
            <dc:title id="t1">The Main Title</dc:title>
            <meta refines="#t1" property="title-type">main</meta>
            <meta refines="#t2" property="title-type">subtitle</meta>
            <meta refines="#t1" property="file-as">Main Title, The</meta>
            <dc:creator>Epub Author</dc:creator>
            <dc:language>en</dc:language>
            <dc:subject>Mystery</dc:subject>
            <meta name="cover" content="cover-image"/>
          </metadata>
          <manifest>
            <item id="cover-image" href="images/cover.png" media-type="image/png" properties="cover-image"/>
          </manifest>
        </package>
        """;

    private const string Container = """
        <?xml version="1.0"?>
        <container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
          <rootfiles><rootfile full-path="OEBPS/content.opf" media-type="application/oebps-package+xml"/></rootfiles>
        </container>
        """;

    private static readonly SemaphoreSlim _lock = new(1, 1);
    private static readonly System.Collections.Generic.HashSet<AcceptanceApplicationFactory> _scanned = [];

    private readonly AcceptanceApplicationFactory _factory;

    public BookMetadataAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Books_MatchRecording()
    {
        await EnsureLibraryAsync();
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", TestContext.Current.CancellationToken))!["Id"]!.GetValue<string>();

        var books = await recorder.SendAsync(HttpMethod.Get, $"/Items?userId={user}&recursive=true&includeItemTypes=Book&sortBy=Path&fields=Path,People,Genres,Studios,ProviderIds,Overview,SortName,PremiereDate&enableImages=false");
        foreach (var book in (JsonNode.Parse(books)!["Items"] as JsonArray ?? []).OfType<JsonObject>())
        {
            await recorder.SendAsync(HttpMethod.Get, $"/Items/{book["Id"]}/Images");
        }

        await recorder.SendAsync(HttpMethod.Get, $"/Persons?userId={user}&sortBy=SortName");
        await recorder.SendAsync(HttpMethod.Get, $"/Genres?userId={user}&sortBy=SortName&includeItemTypes=Book");
        recorder.Verify(Suite, "flow-books");
    }

    private static byte[] Epub(params (string Name, byte[] Body)[] entries)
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

    private async Task EnsureLibraryAsync()
    {
        await _lock.WaitAsync(TestContext.Current.CancellationToken);
        try
        {
            if (!_scanned.Add(_factory))
            {
                return;
            }

            using var client = await _factory.CreateAuthenticatedClientAsync();
            var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "books-" + Path.GetFileName(_factory.Root));
            var png = Convert.FromBase64String(Png);
            static byte[] Utf8(string text) => System.Text.Encoding.UTF8.GetBytes(text);

            OfflineLibraries.Write(root, "Wanda Writer/Book One/Book One.epub", Epub(("mimetype", Utf8("application/epub+zip"))));
            OfflineLibraries.Write(root, "Wanda Writer/Book One/metadata.opf", CalibreOpf);
            OfflineLibraries.Write(root, "Wanda Writer/Book One/cover.png", png);
            OfflineLibraries.Write(root, "Solo Author/Book Two.pdf", "not really a pdf");
            OfflineLibraries.Write(root, "Solo Author/Book Two.opf", NamedOpf);
            OfflineLibraries.Write(root, "Epub Author/Book Three.epub", Epub(
                ("mimetype", Utf8("application/epub+zip")),
                ("META-INF/container.xml", Utf8(Container)),
                ("OEBPS/content.opf", Utf8(EpubOpf)),
                ("OEBPS/images/cover.png", png)));
            OfflineLibraries.Write(root, "Epub Author/Broken.epub", Epub(("mimetype", Utf8("application/epub+zip")), ("META-INF/container.xml", Utf8("<container><rootfiles/></container>"))));

            OfflineLibraries.DisableRemoteFetchers(_factory);
            await OfflineLibraries.AddAsync(_factory, client, "Opf Books", "books", root);
            await _factory.ScanLibraryAsync();
        }
        finally
        {
            _lock.Release();
        }
    }
}
