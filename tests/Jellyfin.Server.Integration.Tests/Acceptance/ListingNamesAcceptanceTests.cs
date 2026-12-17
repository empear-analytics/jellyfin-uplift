using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Which movies a listing of a library itself, without recursion, keeps under the name filters
/// (starting with, from, and before a name, which go by the sort name) and under one or two image
/// types: for a user and for an API key without a user.
/// </summary>
/// <remarks>
/// The files are not real media. One title starts with an article that its sort name drops.
/// </remarks>
public sealed class ListingNamesAcceptanceTests : IClassFixture<ListingNamesAcceptanceTests.ListingNamesFactory>
{
    private const string Suite = "ListingNames";

    private static readonly byte[] _jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0xFF, 0xD9];

    private readonly ListingNamesFactory _factory;

    public ListingNamesAcceptanceTests(ListingNamesFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ListingNames_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "listingnames-" + Path.GetFileName(_factory.Root));
        foreach (var name in new[] { "Apple (2001)", "Banana (2002)", "The Cherry (2003)", "Date (2004)" })
        {
            OfflineLibraries.Write(root, $"{name}/{name}.mkv");
        }

        OfflineLibraries.Write(root, "Apple (2001)/poster.jpg", _jpeg);
        OfflineLibraries.Write(root, "Banana (2002)/poster.jpg", _jpeg);
        OfflineLibraries.Write(root, "Banana (2002)/backdrop.jpg", _jpeg);
        OfflineLibraries.Write(root, "Date (2004)/backdrop.jpg", _jpeg);
        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Named Movies", "movies", root);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var library = JsonNode.Parse(await client.GetStringAsync($"/UserViews?userId={user}", token))!["Items"]!.AsArray()
            .First(v => v!["Name"]!.ToString() == "Named Movies")!["Id"]!.GetValue<string>();

        using (var made = await client.PostAsync(new Uri("/Auth/Keys?app=ListingNames", UriKind.Relative), null, token))
        {
            recorder.Note($"key made: {(int)made.StatusCode}");
        }

        var key = JsonNode.Parse(await client.GetStringAsync("/Auth/Keys", token))!["Items"]!.AsArray()
            .Single(k => k!["AppName"]!.GetValue<string>() == "ListingNames")!["AccessToken"]!.GetValue<string>();
        using var keyed = _factory.CreateClient();
        keyed.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", $"MediaBrowser Token=\"{key}\"");

        var filters = new (string Title, string Query)[]
        {
            ("everything", string.Empty),
            ("starting with b", "nameStartsWith=b"),
            ("starting with C", "nameStartsWith=C"),
            ("starting with The", "nameStartsWith=The"),
            ("from C on", "nameStartsWithOrGreater=C"),
            ("from Cherry on", "nameStartsWithOrGreater=Cherry"),
            ("before C", "nameLessThan=C"),
            ("before Cherry", "nameLessThan=Cherry"),
            ("from B on and before D", "nameStartsWithOrGreater=B&nameLessThan=D"),
            ("with a poster", "imageTypes=Primary"),
            ("with a backdrop", "imageTypes=Backdrop"),
            ("with a poster or a backdrop", "imageTypes=Primary,Backdrop"),
        };

        foreach (var (title, query) in filters)
        {
            recorder.Note($"{title}, for the user: [{await NamesAsync(client, $"userId={user}&parentId={library}&{query}")}]");
            recorder.Note($"{title}, for the key: [{await NamesAsync(keyed, $"parentId={library}&{query}")}]");
        }

        recorder.Verify(Suite, "listing-names");

        async Task<string> NamesAsync(HttpClient http, string query)
            => string.Join(", ", JsonNode.Parse(await http.GetStringAsync($"/Items?{query}&sortBy=SortName&enableImages=false", token))!["Items"]!.AsArray()
                .Select(i => i!["Name"]!.ToString()));
    }

#pragma warning disable CA1034 // Nested types should not be visible: the fixture belongs to this suite alone.
    /// <summary>
    /// The acceptance server of this suite alone.
    /// </summary>
    public sealed class ListingNamesFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034
}
