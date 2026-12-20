using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Acceptance tests for comic books: metadata from a ComicInfo.xml inside the archive or next to
/// it, from a ComicBookInfo comment on the archive, and covers taken from the archives.
/// </summary>
/// <remarks>
/// A class of its own, with a book library of its own that reads covers from the archives and
/// fetches nothing. Set JELLYFIN_ACCEPTANCE_RECORD=1 to (re)record.
/// </remarks>
[TestCaseOrderer(typeof(OrdinalTestCaseOrderer))]
public sealed class ComicAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "Comics";
    private const string Covers = "Comic Book Archive Cover Extractor";
    private const string Epub = "EPUB Metadata";

    private const string Png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==";

    private const string ComicInfo = """
        <?xml version="1.0" encoding="utf-8"?>
        <ComicInfo xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
          <Title>The First Issue</Title>
          <Series>Series A</Series>
          <Number>1</Number>
          <Summary>An issue with a ComicInfo.xml inside.</Summary>
          <Year>2001</Year>
          <Month>2</Month>
          <Day>3</Day>
          <Genre>Superhero, Action , </Genre>
          <Publisher>Acceptance Comics</Publisher>
          <AlternateSeries>Crossover Event</AlternateSeries>
          <Writer>Wri Ter, Co Writer</Writer>
          <Penciller>Pen Ciller</Penciller>
          <Inker>In Ker</Inker>
          <Letterer>Let Terer</Letterer>
          <CoverArtist>Cov Er</CoverArtist>
          <Colorist>Col Orist</Colorist>
          <Colourist>Col Ourist</Colourist>
          <LanguageISO>ja</LanguageISO>
          <Manga>Yes</Manga>
        </ComicInfo>
        """;

    private const string ExternalInfo = """
        <?xml version="1.0" encoding="utf-8"?>
        <ComicInfo>
          <Title>Third, From Beside</Title>
          <Number>not a number</Number>
          <Year>2003</Year>
          <Month>13</Month>
          <LanguageISO>no-such-language</LanguageISO>
          <Manga>No</Manga>
        </ComicInfo>
        """;

    private readonly AcceptanceApplicationFactory _factory;

    public ComicAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Comics_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", TestContext.Current.CancellationToken))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "comics-" + Path.GetFileName(_factory.Root));
        var png = Convert.FromBase64String(Png);
        static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);

        var comicBookInfo = JsonSerializer.Serialize(new JsonObject
        {
            ["appID"] = "Acceptance/1.0",
            ["lastModified"] = "2020-01-01 00:00:00",
            ["ComicBookInfo/1.0"] = new JsonObject
            {
                ["series"] = "Series A",
                ["title"] = "The Second Issue",
                ["publisher"] = "Acceptance Comics",
                ["publicationMonth"] = 4,
                ["publicationYear"] = 2002,
                ["issue"] = 2,
                ["numberOfIssues"] = 12,
                ["volume"] = 1,
                ["numberOfVolumes"] = 1,
                ["rating"] = 4,
                ["genre"] = "Adventure",
                ["language"] = "English",
                ["country"] = "Sweden",
                ["credits"] = new JsonArray(
                    new JsonObject { ["person"] = "Wri Ter", ["role"] = "Writer" },
                    new JsonObject { ["person"] = "Art Ist", ["role"] = "Artist" },
                    new JsonObject { ["person"] = "Ed Itor", ["role"] = "Editor" },
                    new JsonObject { ["person"] = "Odd One", ["role"] = "Caterer" }),
                ["tags"] = new JsonArray("tagged", "comic"),
                ["comments"] = "An issue with a ComicBookInfo comment."
            }
        });

        OfflineLibraries.Write(root, "Series A/Issue 1.cbz", Zip(null, ("ComicInfo.xml", Utf8(ComicInfo)), ("page01.png", png), ("cover.png", png)));
        // The same ComicInfo.xml with a clean genre list: the one above ends in a comma, and the
        // empty genre after it makes the server drop all of that issue's metadata.
        OfflineLibraries.Write(root, "Series A/Issue 5.cbz", Zip(null, ("ComicInfo.xml", Utf8(ComicInfo.Replace("Superhero, Action , ", "Superhero, Action", StringComparison.Ordinal).Replace("<Number>1</Number>", "<Number>5</Number>", StringComparison.Ordinal))), ("cover.jpg", png)));
        OfflineLibraries.Write(root, "Series A/Issue 2.cbz", Zip(comicBookInfo, ("002.png", png), ("001.png", png)));
        OfflineLibraries.Write(root, "Series B/Issue 3.cbz", Zip(null, ("pages/a.txt", Utf8("no images here"))));
        OfflineLibraries.Write(root, "Series B/Issue 3.xml", ExternalInfo);
        OfflineLibraries.Write(root, "Series B/Issue 4.cbz", Zip("{ not json", ("x.jpg", png)));
        OfflineLibraries.Write(root, "Series B/Broken.cbz", "not really an archive");
        OfflineLibraries.DisableRemoteFetchers(_factory, Covers, Epub);
        await OfflineLibraries.AddAsync(_factory, client, "Comic Library", "books", root, imageFetchers: [Covers, Epub]);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var books = await recorder.SendAsync(HttpMethod.Get, $"/Items?userId={user}&recursive=true&includeItemTypes=Book&sortBy=Path&fields=Path,People,Genres,Studios,Tags,Overview,ProviderIds,ProductionLocations&enableImages=true", unordered: true);
        foreach (var book in (JsonNode.Parse(books)!["Items"] as JsonArray ?? []).OfType<JsonObject>().OrderBy(b => b["Path"]!.GetValue<string>(), StringComparer.Ordinal))
        {
            await recorder.SendAsync(HttpMethod.Get, $"/Items/{book["Id"]}/Images");
        }

        recorder.Verify(Suite, "flow-comics");
    }

    private static byte[] Zip(string? comment, params (string Name, byte[] Body)[] entries)
    {
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, true))
        {
            if (comment is not null)
            {
                zip.Comment = comment;
            }

            foreach (var (name, body) in entries)
            {
                using var stream = zip.CreateEntry(name).Open();
                stream.Write(body);
            }
        }

        return memory.ToArray();
    }
}
