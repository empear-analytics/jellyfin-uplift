using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Which folders of a mixed library become shows because of the name of a folder below them: a
/// number and the word season split by a hyphen, a number before the word, the word split by a
/// dot before a number, the word before a number, a number too big to be a season, the word in
/// another language, and no word at all. Each show folder holds one folder with one video, so
/// that only that folder's name decides. Recorded: the items of the library with their kind, name,
/// season number and path.
/// </summary>
public sealed class MixedSeasonsAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "MixedSeasons";

    private static readonly (string Show, string Folder)[] _layout =
    [
        ("Show Hyphen", "1st Sea-son"),
        ("Show Ordinal", "2nd Season"),
        ("Show Dotted", "Sea.son 3"),
        ("Show Plain", "Season 4"),
        ("Show Huge", "99999999999 Season"),
        ("Show Foreign", "Staffel 6"),
        ("Show Bare", "7"),
        ("Show Prefixed", "S08"),
    ];

    private readonly AcceptanceApplicationFactory _factory;

    public MixedSeasonsAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task MixedSeasons_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var mixed = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "mixed-seasons-" + Path.GetFileName(_factory.Root));

        foreach (var (show, folder) in _layout)
        {
            OfflineLibraries.Write(mixed, $"{show}/{folder}/clip.mkv", "x");
        }

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Mixed Seasons", null, mixed);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var view = JsonNode.Parse(await client.GetStringAsync($"/UserViews?userId={user}", token))!["Items"]!.AsArray()
            .First(v => v!["Name"]!.GetValue<string>() == "Mixed Seasons")!["Id"]!.GetValue<string>();
        var items = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&parentId={view}&recursive=true&fields=Path&enableImages=false&enableUserData=false", token))!["Items"]!.AsArray();
        recorder.Note($"items in the mixed library: {items.Count}");
        foreach (var line in items.Select(Describe).Order(StringComparer.Ordinal))
        {
            recorder.Note("  " + line);
        }

        recorder.Verify(Suite, "flow-mixed-seasons");

        string Describe(JsonNode? item)
        {
            var path = item!["Path"]?.GetValue<string>() ?? string.Empty;
            var relative = path.StartsWith(mixed, StringComparison.Ordinal) ? path[mixed.Length..].TrimStart('/', '\\').Replace('\\', '/') : "-";
            return $"{relative} | {item["Type"]} | {item["Name"]} | season {item["IndexNumber"]?.ToString() ?? "-"}";
        }
    }
}
