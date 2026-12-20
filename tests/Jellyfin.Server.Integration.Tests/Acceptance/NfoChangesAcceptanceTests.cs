using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Which rewritten .nfo files a library scan reads again: the scan takes an .nfo whose time is more
/// than a minute after the show was last saved, and passes over one written within that minute.
/// Three shows: one whose tvshow.nfo is rewritten with a time five minutes ahead, one whose
/// tvshow.nfo is rewritten at once, and one without an .nfo. The rewritten files add a plot.
/// Recorded: each show's name and plot after the first scan and after a second scan.
/// </summary>
/// <remarks>
/// The files are not real media. Shows, not movies: a movie whose file cannot be probed counts as
/// changed on every scan, so it reads its .nfo again whatever the file's time.
/// </remarks>
public sealed class NfoChangesAcceptanceTests : IClassFixture<NfoChangesAcceptanceTests.NfoChangesFactory>
{
    private const string Suite = "NfoChanges";

    private readonly NfoChangesFactory _factory;

    public NfoChangesAcceptanceTests(NfoChangesFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task NfoChanges_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "nfochanges-" + Path.GetFileName(_factory.Root));
        foreach (var name in new[] { "Ahead", "Soon" })
        {
            OfflineLibraries.Write(root, $"{name}/Season 1/{name} S01E01.mkv");
            OfflineLibraries.Write(root, $"{name}/tvshow.nfo", Nfo(name, null));
        }

        OfflineLibraries.Write(root, "Bare/Season 1/Bare S01E01.mkv");
        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Nfo Changes", "tvshows", root);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
        await RecordAsync("after the first scan");

        foreach (var (name, ahead) in new[] { ("Ahead", TimeSpan.FromMinutes(5)), ("Soon", TimeSpan.Zero) })
        {
            var path = Path.Combine(root, name, "tvshow.nfo");
            await File.WriteAllTextAsync(path, Nfo(name, $"Plot of {name}"), token);
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow + ahead);
            recorder.Note($"{name}: tvshow.nfo rewritten, time {(ahead == TimeSpan.Zero ? "now" : "five minutes ahead")}");
        }

        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
        await RecordAsync("after the second scan");

        recorder.Verify(Suite, "nfo-changes");

        async Task RecordAsync(string stage)
        {
            recorder.Note($"== {stage}");
            var shows = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Series&fields=Path,Overview&enableImages=false", token))!["Items"]!.AsArray()
                .Where(m => m!["Path"]!.GetValue<string>().StartsWith(root, StringComparison.Ordinal))
                .OrderBy(m => m!["Path"]!.GetValue<string>(), StringComparer.Ordinal);
            foreach (var show in shows)
            {
                recorder.Note($"{Path.GetFileName(show!["Path"]!.GetValue<string>())}: name \"{show["Name"]}\", plot \"{show["Overview"]?.ToString() ?? "-"}\"");
            }
        }
    }

    private static string Nfo(string name, string? plot)
        => $"<?xml version=\"1.0\" encoding=\"utf-8\" standalone=\"yes\"?>\n<tvshow>\n  <title>{name} Title</title>\n{(plot is null ? string.Empty : $"  <plot>{plot}</plot>\n")}</tvshow>\n";

#pragma warning disable CA1034 // Nested types should not be visible: the fixture belongs to this suite alone.
    /// <summary>
    /// The acceptance server of this suite alone.
    /// </summary>
    public sealed class NfoChangesFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034
}
