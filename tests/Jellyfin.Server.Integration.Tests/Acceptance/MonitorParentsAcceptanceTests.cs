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
/// Two libraries watched in real time whose folders are siblings, one named as the other with a
/// letter more, after watching starts again (a third library is renamed). New movies in each
/// folder reach the library without a scan. Then a library that is not watched: a subtitle is
/// uploaded for one of its movies, and a client reports the movie's folder changed (with a new
/// version of the movie in it) while the subtitle file is still being written by the server.
/// Recorded: the movies of each library, with their versions.
/// </summary>
/// <remarks>
/// The files are not real media. The monitor waits one second for more changes.
/// </remarks>
public sealed class MonitorParentsAcceptanceTests : IClassFixture<MonitorParentsAcceptanceTests.MonitorParentsFactory>
{
    private const string Suite = "MonitorParents";

    private readonly MonitorParentsFactory _factory;

    public MonitorParentsAcceptanceTests(MonitorParentsFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task MonitorParents_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "monitorparents-" + Path.GetFileName(_factory.Root));
        var shelf = Path.Combine(root, "shelf");
        var shelves = Path.Combine(root, "shelfs");
        var quiet = Path.Combine(root, "quiet");

        var system = JsonNode.Parse(await client.GetStringAsync("/System/Configuration", token))!.AsObject();
        system["LibraryMonitorDelay"] = 1;
        await recorder.SendAsync(HttpMethod.Post, "/System/Configuration", system.ToJsonString());

        OfflineLibraries.Write(shelf, "Alpha (2001)/Alpha (2001).mkv");
        OfflineLibraries.Write(shelves, "Beta (2002)/Beta (2002).mkv");
        OfflineLibraries.Write(quiet, "Quiet (2005)/Quiet (2005).mkv");
        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Parents Shelf", "movies", shelf, realtimeMonitor: true);
        await OfflineLibraries.AddAsync(_factory, client, "Parents Shelfs", "movies", shelves, realtimeMonitor: true);
        await OfflineLibraries.AddAsync(_factory, client, "Parents Quiet", "movies", quiet);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
        await NoteAsync("after the scan", shelf, shelves, quiet);

        // Renaming a library stops watching and starts it again for every watched library at once.
        await recorder.SendAsync(HttpMethod.Post, "/Library/VirtualFolders/Name?name=Parents%20Quiet&newName=Parents%20Still&refreshLibrary=false");

        // The watchers are made in the background; give them a moment before the files arrive.
        await Task.Delay(2000, token);
        OfflineLibraries.Write(shelves, "Gamma (2003)/Gamma (2003).mkv");
        OfflineLibraries.Write(shelf, "Delta (2004)/Delta (2004).mkv");
        foreach (var (folder, name) in new[] { (shelves, "Gamma"), (shelf, "Delta") })
        {
            var seen = false;
            for (var attempt = 1; attempt <= 150 && !seen; attempt++)
            {
                seen = (await MoviesAsync(folder)).Any(m => m.StartsWith(name, StringComparison.Ordinal));
                if (!seen)
                {
                    // A change can be missed under load; another change in the folder makes a watched
                    // folder be looked at again (and does nothing in a folder that is not watched).
                    if (attempt % 25 == 0)
                    {
                        var nudge = Path.Combine(folder, "nudge.txt");
                        await File.WriteAllTextAsync(nudge, "nudge", token);
                        File.Delete(nudge);
                    }

                    await Task.Delay(200, token);
                }
            }

            recorder.Note($"{name} added to {Path.GetFileName(folder)}: {(seen ? "seen without a scan" : "not seen within 30 s")}");
        }

        await NoteAsync("after the new files", shelf, shelves);

        var movie = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie&searchTerm=Quiet", token))!["Items"]![0]!["Id"]!.GetValue<string>();
        var srt = "1\n00:00:01,000 --> 00:00:02,000\nQuiet line\n";
        await _factory.WhileRefreshingAsync(async () =>
        {
            await recorder.SendAsync(HttpMethod.Post, $"/Videos/{movie}/Subtitles", JsonSerializer.Serialize(new
            {
                Language = "eng",
                Format = "srt",
                IsForced = false,
                IsHearingImpaired = false,
                Data = Convert.ToBase64String(Encoding.UTF8.GetBytes(srt))
            }));
        });
        var movieFolder = Path.Combine(quiet, "Quiet (2005)");
        recorder.Note("files next to Quiet: " + string.Join(", ", Directory.GetFiles(movieFolder).Select(Path.GetFileName).Order(StringComparer.Ordinal)));

        OfflineLibraries.Write(quiet, "Quiet (2005)/Quiet (2005) - Extended.mkv");
        await recorder.SendAsync(HttpMethod.Post, "/Library/Media/Updated", JsonSerializer.Serialize(new
        {
            Updates = new object[] { new { Path = movieFolder, UpdateType = "Modified" } }
        }));

        // The monitor waits a second for more changes before it refreshes; give it three.
        await Task.Delay(3000, token);
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
        await NoteAsync("after the report", quiet);

        recorder.Verify(Suite, "flow-monitor-parents");

        async Task<string[]> MoviesAsync(string folder)
            => [.. JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie&fields=Path,MediaSources&enableImages=false", token))!["Items"]!.AsArray()
                .Where(m => m!["Path"]!.GetValue<string>().StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                .Select(m => $"{m!["Name"]} (versions {m["MediaSources"]?.AsArray().Count ?? 0})")
                .Order(StringComparer.Ordinal)];

        async Task NoteAsync(string stage, params string[] folders)
        {
            foreach (var folder in folders)
            {
                recorder.Note($"{Path.GetFileName(folder)} {stage}: {string.Join(", ", await MoviesAsync(folder))}");
            }
        }
    }

#pragma warning disable CA1034 // Nested types should not be visible: the fixture belongs to this suite alone.
    /// <summary>
    /// The acceptance server of this suite alone.
    /// </summary>
    public sealed class MonitorParentsFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034
}
