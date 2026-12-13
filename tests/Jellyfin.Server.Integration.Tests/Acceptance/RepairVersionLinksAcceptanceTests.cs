using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Server.Migrations.Routines;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// The migration that points every video linked as an alternate version at the primary it belongs
/// to, run on movies whose version links were left as older servers left them: a version whose
/// primary was never recorded, a chain of versions of versions, a version linked both from its
/// own folder and by a user merge, a primary that still names an old primary of its own, a movie
/// linked as a version of itself, and two movies linked as versions of each other. The migration
/// is run twice. Recorded: each movie's primary and whether the server lists it.
/// </summary>
/// <remarks>
/// The routine is internal to the server, so it is found by name and run, as in
/// <see cref="MergeDuplicatePeopleAcceptanceTests"/>, in a scope of the server's container; the
/// links are written to the database directly.
/// </remarks>
public sealed class RepairVersionLinksAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "RepairVersionLinks";

    private static readonly string[] _names = ["Alpha", "Bravo", "Charlie", "Delta", "Echo", "Foxtrot", "Golf", "Hotel", "India", "Juliet", "Kilo", "Lima"];

    private readonly AcceptanceApplicationFactory _factory;

    public RepairVersionLinksAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task RepairVersionLinks_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "repair-version-links-" + Path.GetFileName(_factory.Root));

        foreach (var name in _names)
        {
            OfflineLibraries.Write(root, $"{name} (2020)/{name} (2020).mkv");
        }

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Repair Version Links", "movies", root);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var ids = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie&fields=Path", token))!["Items"]!.AsArray()
            .OfType<JsonObject>()
            .Where(m => m["Path"]!.GetValue<string>().StartsWith(root, StringComparison.Ordinal))
            .ToDictionary(m => Path.GetFileNameWithoutExtension(m["Path"]!.GetValue<string>()).Replace(" (2020)", string.Empty, StringComparison.Ordinal), m => Guid.Parse(m["Id"]!.GetValue<string>()), StringComparer.Ordinal);
        var names = ids.ToDictionary(p => p.Value, p => p.Key);

        // Juliet and Kilo are linked as versions of each other; the migration keeps the one with the
        // lower id, and the ids are random, so the two are named by the order of their ids.
        var (lower, higher) = ids["Juliet"].CompareTo(ids["Kilo"]) < 0 ? (ids["Juliet"], ids["Kilo"]) : (ids["Kilo"], ids["Juliet"]);
        names[lower] = "Loop member with the lower id";
        names[higher] = "Loop member with the higher id";
        var dbFactory = _factory.Services.GetRequiredService<IDbContextFactory<JellyfinDbContext>>();

        async Task NoteAsync(string title)
        {
            recorder.Note("-- " + title);
            var listed = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie&fields=Path", token))!["Items"]!.AsArray()
                .OfType<JsonObject>()
                .Select(m => Guid.Parse(m["Id"]!.GetValue<string>()))
                .ToHashSet();
            var context = await dbFactory.CreateDbContextAsync(token);
            await using (context)
            {
                var rows = await context.BaseItems.Where(b => ids.Values.Contains(b.Id)).Select(b => new { b.Id, b.PrimaryVersionId, b.PresentationUniqueKey }).ToListAsync(token);
                foreach (var row in rows.OrderBy(r => names[r.Id], StringComparer.Ordinal))
                {
                    var primary = row.PrimaryVersionId is Guid p ? (names.TryGetValue(p, out var n) ? n : "an unknown item") : "none";
                    var key = row.PresentationUniqueKey == row.Id.ToString("N") ? "its own" : row.PrimaryVersionId is Guid q && row.PresentationUniqueKey == q.ToString("N") ? "its primary's" : "another";
                    recorder.Note($"{names[row.Id]}: primary {primary}, key {key}, {(listed.Contains(row.Id) ? "listed" : "hidden")}");
                }
            }
        }

        await NoteAsync("after the scan");

        var db = await dbFactory.CreateDbContextAsync(token);
        await using (db)
        {
            void Link(string parent, string child, LinkedChildType type)
                => db.LinkedChildren.Add(new LinkedChildEntity { ParentId = ids[parent], ChildId = ids[child], ChildType = type });

            // A version whose primary was never recorded.
            Link("Alpha", "Bravo", LinkedChildType.LocalAlternateVersion);

            // A chain: a version of a version.
            Link("Charlie", "Delta", LinkedChildType.LinkedAlternateVersion);
            Link("Delta", "Echo", LinkedChildType.LinkedAlternateVersion);

            // A version linked from its own folder and by a user merge.
            Link("Foxtrot", "Golf", LinkedChildType.LinkedAlternateVersion);
            Link("Hotel", "Golf", LinkedChildType.LocalAlternateVersion);

            // A movie linked as a version of itself.
            Link("India", "India", LinkedChildType.LinkedAlternateVersion);

            // Two movies linked as versions of each other.
            Link("Juliet", "Kilo", LinkedChildType.LinkedAlternateVersion);
            Link("Kilo", "Juliet", LinkedChildType.LinkedAlternateVersion);
            await db.SaveChangesAsync(token);

            // A primary that still names an old primary of its own, and a version with a wrong key.
            await db.BaseItems.Where(b => b.Id.Equals(ids["Hotel"])).ExecuteUpdateAsync(s => s.SetProperty(b => b.PrimaryVersionId, ids["Lima"]).SetProperty(b => b.PresentationUniqueKey, ids["Lima"].ToString("N")), token);
            await db.BaseItems.Where(b => b.Id.Equals(ids["Delta"])).ExecuteUpdateAsync(s => s.SetProperty(b => b.PrimaryVersionId, ids["Charlie"]), token);
        }

        await NoteAsync("with the links older servers left");

        async Task MigrateAsync()
        {
            var type = typeof(MergeDuplicatePeople).Assembly.GetType("Jellyfin.Server.Migrations.Routines.RepairAlternateVersionLinks", true)!;
            var scope = _factory.Services.CreateAsyncScope();
            await using (scope)
            {
                var routine = ActivatorUtilities.CreateInstance(scope.ServiceProvider, type);
                await (Task)type.GetMethod("PerformAsync")!.Invoke(routine, [token])!;
            }
        }

        await MigrateAsync();
        await NoteAsync("after the migration");

        await MigrateAsync();
        await NoteAsync("after the migration is run again");

        recorder.Verify(Suite, "flow-repair-version-links");
    }
}
