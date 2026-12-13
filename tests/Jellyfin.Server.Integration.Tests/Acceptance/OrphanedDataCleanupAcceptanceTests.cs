using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Jellyfin.Server.Migrations.Routines;
using MediaBrowser.Controller;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// The migration that removes extracted data left on disk for items that no longer exist, run on
/// data folders as older servers left them: attachments, subtitles, trickplay tiles and chapter
/// images of a movie that still exists and of one that was removed, a chapter image folder of a
/// removed item that holds other data besides, and folders whose names are not item ids or are
/// not under a two-letter prefix. The migration is run twice. Recorded: the folders left.
/// </summary>
/// <remarks>
/// As in <see cref="MergeDuplicatePeopleAcceptanceTests"/>, the routine is run in a scope of the
/// server's container; the leftover folders are made directly.
/// </remarks>
public sealed class OrphanedDataCleanupAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "OrphanedDataCleanup";

    private readonly AcceptanceApplicationFactory _factory;

    public OrphanedDataCleanupAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task OrphanedDataCleanup_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "orphaned-data-" + Path.GetFileName(_factory.Root));

        OfflineLibraries.Write(root, "Still Here (2020)/Still Here (2020).mkv");
        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Orphaned Data", "movies", root);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var kept = Guid.Parse(JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie&fields=Path", token))!["Items"]!.AsArray()
            .OfType<JsonObject>()
            .First(m => m["Path"]!.GetValue<string>().StartsWith(root, StringComparison.Ordinal))["Id"]!.GetValue<string>());
        var removed = Guid.Parse("0f0e0d0c-0b0a-0908-0706-050403020100");
        var removedWithOther = Guid.Parse("1f1e1d1c-1b1a-1918-1716-151413121110");

        var paths = _factory.Services.GetRequiredService<IServerApplicationPaths>();
        var roots = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["attachments"] = Path.Combine(paths.DataPath, "attachments"),
            ["subtitles"] = Path.Combine(paths.DataPath, "subtitles"),
            ["trickplay"] = paths.TrickplayPath,
            ["library"] = Path.Combine(paths.InternalMetadataPath, "library"),
        };
        var labels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [kept.ToString("N")] = "<existing movie>",
            [removed.ToString("N")] = "<removed item>",
            [removedWithOther.ToString("N")] = "<removed item with other data>",
        };

        void Make(string rootKey, params string[] parts)
        {
            var folder = Path.Combine([roots[rootKey], .. parts]);
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "leftover.bin"), "left by an older server");
        }

        foreach (var key in new[] { "attachments", "subtitles", "trickplay" })
        {
            Make(key, kept.ToString("N")[..2], kept.ToString("N"));
            Make(key, removed.ToString("N")[..2], removed.ToString("N"));
            Make(key, "zz", "not-an-item-id");
            Make(key, "long-prefix", removed.ToString("N"));
        }

        Make("library", kept.ToString("N")[..2], kept.ToString("N"), "chapters");
        Make("library", removed.ToString("N")[..2], removed.ToString("N"), "chapters");
        Make("library", removedWithOther.ToString("N")[..2], removedWithOther.ToString("N"), "chapters");
        Make("library", removedWithOther.ToString("N")[..2], removedWithOther.ToString("N"), "other");
        Make("library", "ab", Guid.Parse("2f2e2d2c-2b2a-2928-2726-252423222120").ToString("N"), "no-chapters-here");
        labels[Guid.Parse("2f2e2d2c-2b2a-2928-2726-252423222120").ToString("N")] = "<removed item without chapters>";

        void Note(string title)
        {
            recorder.Note("-- " + title);
            foreach (var (key, folder) in roots.OrderBy(r => r.Key, StringComparer.Ordinal))
            {
                var entries = (Directory.Exists(folder) ? Directory.GetDirectories(folder, "*", SearchOption.AllDirectories) : [])
                        .Where(d => Directory.GetFiles(d).Length > 0)
                        .Select(d => string.Join('/', Path.GetRelativePath(folder, d).Split(Path.DirectorySeparatorChar).Select(p => labels.TryGetValue(p, out var label) ? label : p.Length == 2 ? "<prefix>" : p)))
                        .Where(d => d.Contains('<', StringComparison.Ordinal) || d.Contains("not-an-item-id", StringComparison.Ordinal))
                        .Order(StringComparer.Ordinal);
                recorder.Note($"{key}: {string.Join(", ", entries.DefaultIfEmpty("nothing"))}");
            }
        }

        Note("as older servers left them");

        async Task MigrateAsync()
        {
            var scope = _factory.Services.CreateAsyncScope();
            await using (scope)
            {
                var routine = ActivatorUtilities.CreateInstance<CleanupOrphanedExternalData>(scope.ServiceProvider);
                await routine.PerformAsync(token);
            }
        }

        await MigrateAsync();
        Note("after the migration");

        await MigrateAsync();
        Note("after the migration is run again");

        recorder.Verify(Suite, "flow-orphaned-data-cleanup");
    }
}
