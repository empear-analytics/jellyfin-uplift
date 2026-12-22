using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// What a book library makes of file and folder names: a series with a number, a series year,
/// a count and a year; a title with its series and number in brackets; a number before the
/// title; a title with a year; comics with a volume and a chapter; a plain name; and folders that
/// hold one book, two books or none.
/// </summary>
public sealed class BookNamesAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "BookNames";

    private static readonly string[] _files =
    [
        "Loose/Saga Of Things #3.pdf",
        "Loose/Saga Of Things (1999) #4 (of 7) (2003).pdf",
        "Loose/Saga Of Things #5.0.pdf",
        "Loose/The Lost Map (Saga Of Maps, #2) (2010).epub",
        "Loose/The Found Map (Saga Of Maps, #3).0.mobi",
        "Loose/12 - Twelfth Tale (2012).azw3",
        "Loose/13 - Thirteenth Tale.azw",
        "Loose/Dated Novel (1984).pdf",
        "Loose/Hero Comic v2 c15.cbz",
        "Loose/Hero Comic v3.cbr",
        "Loose/Hero Comic c7.cb7",
        "Loose/Hero Comic v4 c20 (2021).cbt",
        "Loose/Plain Name.pdf",
        "Loose/Not A Book.txt",
        "Folder Series #9/Folder Series #9.pdf",
        "Folder Comic v5 c2/any name.cbz",
        "Folder Dated (1975)/book.pdf",
        "Two Books/First.pdf",
        "Two Books/Second.pdf",
        "Empty Folder/notes.txt",
    ];

    private readonly AcceptanceApplicationFactory _factory;

    public BookNamesAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task BookNames_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "booknames-" + Path.GetFileName(_factory.Root));
        foreach (var file in _files)
        {
            OfflineLibraries.Write(root, file, "not really a book");
        }

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Named Books", "books", root);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var items = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Book&fields=Path,SeriesName&enableImages=false", token))!["Items"]!.AsArray()
            .OfType<JsonObject>()
            .Where(b => b["Path"]?.GetValue<string>().StartsWith(root, StringComparison.Ordinal) == true)
            .Select(b => (Path: Path.GetRelativePath(root, b["Path"]!.GetValue<string>()).Replace('\\', '/'), Book: b))
            .OrderBy(b => b.Path, StringComparer.Ordinal)
            .ToList();
        foreach (var (path, book) in items)
        {
            string Field(string name) => book[name]?.ToString() is { Length: > 0 } value ? value : "-";
            recorder.Note($"{path}: name \"{Field("Name")}\", series \"{Field("SeriesName")}\", volume {Field("ParentIndexNumber")}, number {Field("IndexNumber")}, year {Field("ProductionYear")}");
        }

        var found = items.Select(b => b.Path).ToHashSet();
        recorder.Note("not a book: " + string.Join(", ", _files.Where(f => !found.Contains(f)).Order(StringComparer.Ordinal)));
        recorder.Verify(Suite, "flow-book-names");
    }
}
