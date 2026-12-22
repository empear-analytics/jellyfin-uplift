using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Alternate versions of a video: in a movie library and in a mixed library, a movie with two
/// versions, and a movie with a version cut into two parts beside a version in one file; then
/// the mixed library scanned again after a third version is added. Recorded: each item's type
/// and versions, with the parts of each version.
/// </summary>
public sealed class AlternateVersionsAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "AlternateVersions";

    private readonly AcceptanceApplicationFactory _factory;

    public AlternateVersionsAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task AlternateVersions_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "alternateversions-" + Path.GetFileName(_factory.Root));

        foreach (var library in new[] { "movies", "mixed" })
        {
            OfflineLibraries.Write(root, $"{library}/Versions (2020)/Versions (2020) - 1080p.mkv");
            OfflineLibraries.Write(root, $"{library}/Versions (2020)/Versions (2020) - 720p.mkv");
            OfflineLibraries.Write(root, $"{library}/Stacked (2021)/Stacked (2021) - 1080p - part1.mkv");
            OfflineLibraries.Write(root, $"{library}/Stacked (2021)/Stacked (2021) - 1080p - part2.mkv");
            OfflineLibraries.Write(root, $"{library}/Stacked (2021)/Stacked (2021) - 720p.mkv");
        }

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Versions Movies", "movies", Path.Combine(root, "movies"));
        await OfflineLibraries.AddAsync(_factory, client, "Versions Mixed", null, Path.Combine(root, "mixed"));
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        async Task NoteAsync(string title)
        {
            recorder.Note("-- " + title);
            foreach (var library in new[] { "movies", "mixed" })
            {
                var folder = Path.Combine(root, library);
                var items = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&isFolder=false&fields=Path,MediaSources", token))!["Items"]!.AsArray()
                    .OfType<JsonObject>()
                    .Where(i => i["Path"]!.GetValue<string>().StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                    .OrderBy(i => i["Path"]!.GetValue<string>(), StringComparer.Ordinal);
                foreach (var item in items)
                {
                    var sources = (item["MediaSources"]?.AsArray() ?? []).OfType<JsonObject>()
                        .Select(s => $"{s["Name"]} [{Path.GetFileName(s["Path"]!.GetValue<string>())}]")
                        .Order(StringComparer.Ordinal);
                    recorder.Note($"{library}: {item["Name"]} ({item["Type"]}), file {Path.GetFileName(item["Path"]!.GetValue<string>())}, part count {item["PartCount"]?.ToString() ?? "-"}, versions: {string.Join("; ", sources)}");
                }
            }
        }

        await NoteAsync("after the scan");

        OfflineLibraries.Write(root, "mixed/Versions (2020)/Versions (2020) - 4K.mkv");
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
        await NoteAsync("after a third version is added to the mixed library and it is scanned");

        recorder.Verify(Suite, "flow-alternate-versions");
    }
}
