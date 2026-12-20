using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Acceptance tests for watching library folders: files added, removed and renamed while the
/// server runs reach the library without a scan, and so do changes reported by clients; files in
/// folders that are ignored do not.
/// </summary>
/// <remarks>
/// A class of its own, with a watched movie library of its own and a one-second monitor delay.
/// Each step waits until the library shows the change and then records the library, so the
/// recordings hold the end states only. Set JELLYFIN_ACCEPTANCE_RECORD=1 to (re)record.
/// </remarks>
[TestCaseOrderer(typeof(OrdinalTestCaseOrderer))]
public sealed class LibraryMonitorAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "LibraryMonitor";

    private readonly AcceptanceApplicationFactory _factory;

    public LibraryMonitorAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task WatchedFolder_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", TestContext.Current.CancellationToken))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "watched-" + Path.GetFileName(_factory.Root));

        var system = JsonNode.Parse(await client.GetStringAsync("/System/Configuration", TestContext.Current.CancellationToken))!.AsObject();
        system["LibraryMonitorDelay"] = 1;
        await recorder.SendAsync(HttpMethod.Post, "/System/Configuration", system.ToJsonString());

        OfflineLibraries.Write(root, "First (2001)/First (2001).mkv");
        OfflineLibraries.Write(root, "Second (2002)/Second (2002).mkv");
        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Watched", "movies", root, realtimeMonitor: true);
        await _factory.ScanLibraryAsync();
        await NoteLibraryAsync(recorder, client, user, root, "after the scan", lines => lines.Count == 2);

        OfflineLibraries.Write(root, "@eaDir/Hidden (2003)/Hidden (2003).mkv");
        OfflineLibraries.Write(root, "Third (2003)/Third (2003).mkv");
        await NoteLibraryAsync(recorder, client, user, root, "a folder added (and one in an ignored folder)", lines => Has(lines, "Third"));

        File.Delete(Path.Combine(root, "Second (2002)", "Second (2002).mkv"));
        await NoteLibraryAsync(recorder, client, user, root, "a file deleted", lines => !Has(lines, "Second"));

        Directory.Move(Path.Combine(root, "First (2001)"), Path.Combine(root, "Renamed (2011)"));
        await NoteLibraryAsync(recorder, client, user, root, "a folder renamed", lines => Has(lines, "Renamed") && !Has(lines, "First"));

        File.Move(Path.Combine(root, "Third (2003)", "Third (2003).mkv"), Path.Combine(root, "Third (2003)", "Third (2003) - Extended.mkv"));
        OfflineLibraries.Write(root, "Third (2003)/Third (2003).mkv");
        await NoteLibraryAsync(recorder, client, user, root, "a second version added", lines => lines.Any(l => l.StartsWith("Third", StringComparison.Ordinal) && l.EndsWith("versions: 2", StringComparison.Ordinal)));

        // Changes reported by a client reach the library without the folder being watched.
        await recorder.SendAsync(HttpMethod.Post, "/Library/VirtualFolders/LibraryOptions", JsonSerializer.Serialize(new
        {
            Id = await LibraryIdAsync(client),
            LibraryOptions = new { EnableRealtimeMonitor = false, TypeOptions = Array.Empty<object>() }
        }));
        OfflineLibraries.Write(root, "Reported (2004)/Reported (2004).mkv");
        await recorder.SendAsync(HttpMethod.Post, "/Library/Media/Updated", JsonSerializer.Serialize(new
        {
            Updates = new object[]
            {
                new { Path = Path.Combine(root, "Reported (2004)", "Reported (2004).mkv"), UpdateType = "Created" },
                new { Path = Path.Combine(root, "@eaDir", "Hidden (2003)"), UpdateType = "Modified" },
                new { Path = Path.Combine(root, ".hidden.mkv"), UpdateType = "Created" }
            }
        }));
        await NoteLibraryAsync(recorder, client, user, root, "a file reported as created", lines => Has(lines, "Reported"));

        await recorder.SendAsync(HttpMethod.Post, "/Library/Movies/Updated?imdbId=tt9999999");
        await recorder.SendAsync(HttpMethod.Post, "/Library/Movies/Updated");
        await recorder.SendAsync(HttpMethod.Post, "/Library/Series/Updated?tvdbId=999999");
        await recorder.SendAsync(HttpMethod.Post, "/Library/Media/Updated", JsonSerializer.Serialize(new { Updates = Array.Empty<object>() }));

        recorder.Verify(Suite, "flow-watched-folder");
    }

    private static bool Has(List<string> lines, string prefix) => lines.Any(n => n.StartsWith(prefix, StringComparison.Ordinal));

    private static async Task<string> LibraryIdAsync(HttpClient client)
    {
        var folders = JsonNode.Parse(await client.GetStringAsync("/Library/VirtualFolders", TestContext.Current.CancellationToken))!.AsArray();
        return folders.First(f => f!["Name"]!.GetValue<string>() == "Watched")!["ItemId"]!.GetValue<string>();
    }

    private static async Task NoteLibraryAsync(HttpRecorder recorder, HttpClient client, string user, string root, string step, Func<List<string>, bool> done)
    {
        List<string> lines = [];
        for (var attempt = 1; attempt <= 300; attempt++)
        {
            var body = await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie&fields=Path,MediaSources&enableImages=false", TestContext.Current.CancellationToken);
            var movies = (JsonNode.Parse(body)!["Items"] as JsonArray ?? []).OfType<JsonObject>()
                .Where(m => m["Path"]!.GetValue<string>().StartsWith(root, StringComparison.Ordinal))
                .ToList();
            lines = [.. movies
                .Select(m => $"{m["Name"]} | {Path.GetRelativePath(root, m["Path"]!.GetValue<string>()).Replace('\\', '/')} | versions: {(m["MediaSources"] as JsonArray)?.Count ?? 0}")
                .Order(StringComparer.Ordinal)];
            if (done(lines))
            {
                break;
            }

            // Under load a change can be missed (or come before the folder is watched); every 10 s
            // without it, another change in the folder makes the server look at the folder again.
            if (attempt % 50 == 0)
            {
                var nudge = Path.Combine(root, "nudge.txt");
                await File.WriteAllTextAsync(nudge, "nudge", TestContext.Current.CancellationToken);
                File.Delete(nudge);
            }

            await Task.Delay(200, TestContext.Current.CancellationToken);
        }

        recorder.Note($"-- {step}:");
        foreach (var line in lines)
        {
            recorder.Note(line);
        }
    }
}
