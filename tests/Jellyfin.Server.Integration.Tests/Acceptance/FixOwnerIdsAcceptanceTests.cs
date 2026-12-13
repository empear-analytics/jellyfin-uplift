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
/// The migration that repairs owner relationships between videos, run on a movie library left as
/// an older server left it: a movie stored twice under one path (once with a trailer, once
/// without), a movie stored twice with neither copy owning anything, a movie owned by another
/// movie, a movie owned by an item that no longer exists, a trailer whose owner no longer exists,
/// a trailer of a removed item in a folder that holds no movie, and a version linked to its
/// primary whose primary was never recorded. The migration is run twice. Recorded: each item
/// stored under the library, with its owner and primary.
/// </summary>
/// <remarks>
/// As in <see cref="MergeDuplicatePeopleAcceptanceTests"/>, the routine is run in a scope of the
/// server's container, and the damage is written to the database directly, on a connection that
/// does not check foreign keys (an owner that no longer exists cannot be written otherwise).
/// </remarks>
public sealed class FixOwnerIdsAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "FixOwnerIds";

    private readonly AcceptanceApplicationFactory _factory;

    public FixOwnerIdsAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task FixOwnerIds_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "fix-owner-ids-" + Path.GetFileName(_factory.Root));

        foreach (var name in new[] { "Alpha", "Bravo", "Charlie", "Delta", "Echo", "Twice Plain", "Twice Trailer" })
        {
            OfflineLibraries.Write(root, $"{name} (2020)/{name} (2020).mkv");
        }

        OfflineLibraries.Write(root, "Twice Trailer (2020)/Twice Trailer (2020)-trailer.mkv");
        OfflineLibraries.Write(root, "Echo (2020)/Echo (2020)-trailer.mkv");

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Fix Owner Ids", "movies", root);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var dbFactory = _factory.Services.GetRequiredService<IDbContextFactory<JellyfinDbContext>>();
        var labels = new Dictionary<Guid, string>();
        var ids = new Dictionary<string, Guid>(StringComparer.Ordinal);
        var missing = Guid.Parse("3f3e3d3c-3b3a-3938-3736-353433323130");
        labels[missing] = "an item that no longer exists";

        var context0 = await dbFactory.CreateDbContextAsync(token);
        await using (context0)
        {
            var rows = await context0.BaseItems.Where(b => b.Path != null && b.Path.StartsWith(root)).Select(b => new { b.Id, b.Path, b.Type }).ToListAsync(token);
            foreach (var row in rows.Where(r => r.Path!.EndsWith(".mkv", StringComparison.Ordinal)))
            {
                var label = Path.GetFileNameWithoutExtension(row.Path)!.Replace(" (2020)", string.Empty, StringComparison.Ordinal);
                labels[row.Id] = label;
                ids[label] = row.Id;
            }
        }

        var copyPlain = Guid.Parse("4f4e4d4c-4b4a-4948-4746-454443424140");
        var copyTrailer = Guid.Parse("5f5e5d5c-5b5a-5958-5756-555453525150");
        var strayTrailer = Guid.Parse("6f6e6d6c-6b6a-6968-6766-656463626160");
        labels[copyPlain] = "Twice Plain (newer copy)";
        labels[copyTrailer] = "Twice Trailer (newer copy)";
        labels[strayTrailer] = "Stray-trailer";

        async Task NoteAsync(string title)
        {
            recorder.Note("-- " + title);
            var context = await dbFactory.CreateDbContextAsync(token);
            await using (context)
            {
                var rows = await context.BaseItems
                    .Where(b => labels.Keys.Contains(b.Id))
                    .Select(b => new { b.Id, b.Type, b.OwnerId, b.PrimaryVersionId, b.ExtraType })
                    .ToListAsync(token);
                foreach (var row in rows.OrderBy(r => labels[r.Id], StringComparer.Ordinal))
                {
                    string Label(Guid? id) => id is Guid g ? labels.GetValueOrDefault(g, "another item") : "none";
                    recorder.Note($"{labels[row.Id]}: {row.Type.Split('.')[^1]}, extra {row.ExtraType?.ToString() ?? "none"}, owner {Label(row.OwnerId)}, primary {Label(row.PrimaryVersionId)}");
                }

                var gone = labels.Keys.Except(rows.Select(r => r.Id)).Where(id => !id.Equals(missing)).Select(id => labels[id]).Order(StringComparer.Ordinal);
                recorder.Note($"not stored: {string.Join(", ", gone.DefaultIfEmpty("nothing"))}");
            }
        }

        await NoteAsync("after the scan");

        var db = await dbFactory.CreateDbContextAsync(token);
        await using (db)
        {
            // The owner is a foreign key now; older servers left owners that no longer exist, so the
            // damage is written on a connection that does not check foreign keys.
            await db.Database.OpenConnectionAsync(token);
            await db.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys = OFF", token);

            // Two movies stored twice under one path: the newer copies own nothing.
            foreach (var (original, copy) in new[] { ("Twice Plain", copyPlain), ("Twice Trailer", copyTrailer) })
            {
                var row = await db.BaseItems.AsNoTracking().SingleAsync(b => b.Id.Equals(ids[original]), token);
                row.Id = copy;
                row.PresentationUniqueKey = copy.ToString("N");
                row.DateCreated = row.DateCreated?.AddDays(1);
                db.BaseItems.Add(row);
            }

            // A trailer of a removed item, in a folder that holds no movie.
            var trailer = await db.BaseItems.AsNoTracking().SingleAsync(b => b.Id.Equals(ids["Echo-trailer"]), token);
            trailer.Id = strayTrailer;
            trailer.Path = Path.Combine(root, "Removed (2019)", "Stray-trailer.mkv");
            trailer.PresentationUniqueKey = strayTrailer.ToString("N");
            trailer.OwnerId = missing;
            db.BaseItems.Add(trailer);

            // A version linked to its primary whose primary was never recorded.
            db.LinkedChildren.Add(new LinkedChildEntity { ParentId = ids["Delta"], ChildId = ids["Charlie"], ChildType = LinkedChildType.LocalAlternateVersion });
            await db.SaveChangesAsync(token);

            await db.BaseItems.Where(b => b.Id.Equals(ids["Bravo"])).ExecuteUpdateAsync(s => s.SetProperty(b => b.OwnerId, ids["Alpha"]), token);
            await db.BaseItems.Where(b => b.Id.Equals(ids["Echo"])).ExecuteUpdateAsync(s => s.SetProperty(b => b.OwnerId, missing), token);
            await db.BaseItems.Where(b => b.Id.Equals(ids["Echo-trailer"])).ExecuteUpdateAsync(s => s.SetProperty(b => b.OwnerId, missing), token);
        }

        await NoteAsync("as an older server left it");

        async Task MigrateAsync()
        {
            var scope = _factory.Services.CreateAsyncScope();
            await using (scope)
            {
                var routine = ActivatorUtilities.CreateInstance<FixIncorrectOwnerIdRelationships>(scope.ServiceProvider);
                await routine.PerformAsync(token);
            }
        }

        await MigrateAsync();
        await NoteAsync("after the migration");

        await MigrateAsync();
        await NoteAsync("after the migration is run again");

        recorder.Verify(Suite, "flow-fix-owner-ids");
    }
}
