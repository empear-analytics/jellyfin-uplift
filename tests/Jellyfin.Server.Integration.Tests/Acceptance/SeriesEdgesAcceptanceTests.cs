using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// The edges of a show: a show in two folders of a library that groups shows, with extras in one
/// of them (the two folders are recorded alike, since which one keeps the show varies); a show with a custom id from its NFO; the same in a library that does not group shows;
/// and a show in a mixed library whose NFO title carries the year. Recorded: each show with its
/// year, counts and aspect ratio, its seasons, its children, and its extras.
/// </summary>
public sealed class SeriesEdgesAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "SeriesEdges";

    private readonly AcceptanceApplicationFactory _factory;

    public SeriesEdgesAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task SeriesEdges_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var stamp = Path.GetFileName(_factory.Root);
        var first = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "series-grouped-a-" + stamp);
        var second = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "series-grouped-b-" + stamp);
        var ungrouped = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "series-ungrouped-" + stamp);
        var mixed = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "series-mixed-" + stamp);
        var roots = new[] { first, second, ungrouped, mixed };

        OfflineLibraries.Write(first, "Twin Show/Season 1/Twin Show S01E01.mkv", "x");
        OfflineLibraries.Write(second, "Twin Show/Season 1/Twin Show S01E02.mkv", "x");
        OfflineLibraries.Write(second, "Twin Show/Season 2/Twin Show S02E01.mkv", "x");
        OfflineLibraries.Write(second, "Twin Show/extras/Behind The Twins.mkv", "x");
        OfflineLibraries.Write(first, "Custom Show/tvshow.nfo", "<tvshow><title>Custom Show</title><uniqueid type=\"custom\">custom-show-key</uniqueid><tvdbid>424242</tvdbid></tvshow>");
        OfflineLibraries.Write(first, "Custom Show/Season 1/Custom Show S01E01.mkv", "x");
        OfflineLibraries.Write(ungrouped, "Lone Show/Season 1/Lone Show S01E01.mkv", "x");
        OfflineLibraries.Write(ungrouped, "Lone Show/Season 1/Lone Show S01E02.mkv", "x");
        OfflineLibraries.Write(ungrouped, "Lone Show/extras/Behind The Lone.mkv", "x");
        OfflineLibraries.Write(mixed, "Old Show (1987)/tvshow.nfo", "<tvshow><title>Old Show (1987)</title></tvshow>");
        OfflineLibraries.Write(mixed, "Old Show (1987)/Season 1/Old Show S01E01.mkv", "x");

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Series Grouped", "tvshows", first);
        using (var content = new StringContent(JsonSerializer.Serialize(new { Name = "Series Grouped", Path = second }), Encoding.UTF8, "application/json"))
        {
            using var added = await client.PostAsync(new Uri("/Library/VirtualFolders/Paths?refreshLibrary=false", UriKind.Relative), content, token);
            recorder.Note($"second folder added: {(int)added.StatusCode}");
        }

        await OfflineLibraries.AddAsync(_factory, client, "Series Ungrouped", "tvshows", ungrouped);
        var folder = JsonNode.Parse(await client.GetStringAsync("/Library/VirtualFolders", token))!.AsArray().First(f => f!["Name"]!.GetValue<string>() == "Series Ungrouped")!;
        var options = folder["LibraryOptions"]!.AsObject();
        options["EnableAutomaticSeriesGrouping"] = false;
        var body = new JsonObject { ["Id"] = folder["ItemId"]!.GetValue<string>(), ["LibraryOptions"] = options.DeepClone() };
        using (var content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"))
        {
            using var changed = await client.PostAsync(new Uri("/Library/VirtualFolders/LibraryOptions", UriKind.Relative), content, token);
            recorder.Note($"grouping turned off: {(int)changed.StatusCode}");
        }

        await OfflineLibraries.AddAsync(_factory, client, "Series Mixed", null, mixed);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        string Rel(JsonNode? item)
        {
            var path = item?["Path"]?.GetValue<string>() ?? string.Empty;
            var root = roots.FirstOrDefault(r => path.StartsWith(r, StringComparison.Ordinal));
            if (root is null)
            {
                return "-";
            }

            // Which of the two folders keeps the merged show and each season varies from scan to scan.
            var label = root == first || root == second ? "series-grouped" : Path.GetFileName(root)[..^(stamp.Length + 1)];
            return label + "/" + path[(root.Length + 1)..].Replace('\\', '/');
        }

        var shows = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Series&fields=Path,ChildCount,RecursiveItemCount,PrimaryImageAspectRatio,ProviderIds,ProductionYear&enableImages=false", token))!["Items"]!.AsArray()
            .Where(s => roots.Any(r => s!["Path"]!.GetValue<string>().StartsWith(r, StringComparison.Ordinal)))
            .OrderBy(s => Rel(s), StringComparer.Ordinal)
            .ToList();
        recorder.Note($"shows: {shows.Count}");
        foreach (var show in shows)
        {
            var id = show!["Id"]!.GetValue<string>();
            var single = JsonNode.Parse(await client.GetStringAsync($"/Items/{id}?userId={user}", token))!;
            var ids = show["ProviderIds"]!.AsObject().OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}={p.Value}");
            recorder.Note($"-- {Rel(show)}: {show["Name"]}, year {show["ProductionYear"]?.ToString() ?? "-"}, children {show["ChildCount"]?.ToString() ?? "-"} / {single["ChildCount"]?.ToString() ?? "-"}, recursive {show["RecursiveItemCount"]?.ToString() ?? "-"}, aspect {show["PrimaryImageAspectRatio"]?.ToString() ?? "-"}, ids [{string.Join(", ", ids)}]");

            var seasons = JsonNode.Parse(await client.GetStringAsync($"/Shows/{id}/Seasons?userId={user}&fields=Path", token))!["Items"]!.AsArray();
            recorder.Note($"   seasons: {string.Join(", ", seasons.Select(s => $"{s!["Name"]} ({Rel(s)})").Order(StringComparer.Ordinal))}");
            var children = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&parentId={id}&fields=Path&enableImages=false", token))!["Items"]!.AsArray();
            recorder.Note($"   children: {string.Join(", ", children.Select(c => $"{c!["Type"]} {c["Name"]}").Order(StringComparer.Ordinal))}");
            var episodes = JsonNode.Parse(await client.GetStringAsync($"/Shows/{id}/Episodes?userId={user}&fields=Path", token))!["Items"]!.AsArray();
            recorder.Note($"   episodes: {string.Join(", ", episodes.Select(e => Rel(e)).Order(StringComparer.Ordinal))}");
            var extras = JsonNode.Parse(await client.GetStringAsync($"/Items/{id}/SpecialFeatures?userId={user}", token))!.AsArray();
            recorder.Note($"   extras: {string.Join(", ", extras.Select(e => $"{e!["Name"]} ({e["ExtraType"]})").Order(StringComparer.Ordinal))}");
        }

        recorder.Verify(Suite, "flow-series-edges");
    }
}
