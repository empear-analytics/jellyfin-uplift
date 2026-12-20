#pragma warning disable RS0030 // Do not use banned APIs

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations;
using Jellyfin.Server.ServerSetupApp;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Server.Migrations.Routines;

public partial class MergeDuplicatePeople
{
    private async Task MergePersonBaseItemsAsync(JellyfinDbContext context, CancellationToken cancellationToken)
    {
        var persons = await context.BaseItems
            .Where(b => b.Type == PersonType && b.Name != null)
            .Select(b => new { b.Id, b.Name, b.DateCreated })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var groups = persons
            .GroupBy(p => p.Name!.ToLowerInvariant())
            .Where(g => g.Count() > 1)
            .ToList();

        if (groups.Count == 0)
        {
            _logger.LogInformation("No case-only duplicate Person BaseItems found.");
            return;
        }

        _logger.LogInformation("Found {Count} groups of case-only duplicate Person BaseItems.", groups.Count);

        var idsToDelete = new List<Guid>();
        foreach (var group in groups)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var groupIds = group.Select(g => g.Id).ToArray();

            // Pick the keeper: the Person with the most UserData rows (favorites, image
            // refresh state) is the one users have actually interacted with.
            var stats = await context.BaseItems
                .Where(b => groupIds.Contains(b.Id))
                .Select(b => new
                {
                    b.Id,
                    b.Name,
                    b.DateCreated,
                    UserDataCount = context.UserData.Count(u => u.ItemId == b.Id),
                    LinkedCount = context.LinkedChildren.Count(l => l.ParentId == b.Id || l.ChildId == b.Id),
                })
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            var keeper = stats
                .OrderByDescending(s => s.UserDataCount)
                .ThenByDescending(s => s.LinkedCount)
                .ThenBy(s => s.DateCreated)
                .First();

            foreach (var dup in stats.Where(s => s.Id != keeper.Id))
            {
                var keeperId = keeper.Id;
                var dupId = dup.Id;

                await RepointDuplicateReferencesAsync(context, keeperId, dupId, cancellationToken).ConfigureAwait(false);

                idsToDelete.Add(dupId);
            }

            _logger.LogDebug(
                "Merged Person BaseItems for '{Name}' into {KeeperId} ({Removed} removed).",
                keeper.Name,
                keeper.Id,
                stats.Count - 1);
        }

        if (idsToDelete.Count == 0)
        {
            return;
        }

        DeleteMergedPersons(idsToDelete, cancellationToken);
    }

    private static async Task RepointDuplicateReferencesAsync(JellyfinDbContext context, Guid keeperId, Guid dupId, CancellationToken cancellationToken)
    {
        await context.BaseItems
            .Where(b => b.ParentId == dupId)
            .ExecuteUpdateAsync(s => s.SetProperty(b => b.ParentId, keeperId), cancellationToken)
            .ConfigureAwait(false);

        await context.BaseItems
            .Where(b => b.OwnerId == dupId)
            .ExecuteUpdateAsync(s => s.SetProperty(b => b.OwnerId, keeperId), cancellationToken)
            .ConfigureAwait(false);

        await context.AncestorIds
            .Where(a => a.ParentItemId == dupId
                && context.AncestorIds.Any(k => k.ParentItemId == keeperId && k.ItemId == a.ItemId))
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
        await context.AncestorIds
            .Where(a => a.ParentItemId == dupId)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.ParentItemId, keeperId), cancellationToken)
            .ConfigureAwait(false);

        await RepointLinkedAndUserDataReferencesAsync(context, keeperId, dupId, cancellationToken).ConfigureAwait(false);
    }

    private static async Task RepointLinkedAndUserDataReferencesAsync(JellyfinDbContext context, Guid keeperId, Guid dupId, CancellationToken cancellationToken)
    {
        await context.LinkedChildren
            .Where(l => l.ParentId == dupId
                && context.LinkedChildren.Any(k => k.ParentId == keeperId && k.ChildId == l.ChildId))
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
        await context.LinkedChildren
            .Where(l => l.ParentId == dupId)
            .ExecuteUpdateAsync(s => s.SetProperty(l => l.ParentId, keeperId), cancellationToken)
            .ConfigureAwait(false);
        await context.LinkedChildren
            .Where(l => l.ChildId == dupId
                && context.LinkedChildren.Any(k => k.ChildId == keeperId && k.ParentId == l.ParentId))
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
        await context.LinkedChildren
            .Where(l => l.ChildId == dupId)
            .ExecuteUpdateAsync(s => s.SetProperty(l => l.ChildId, keeperId), cancellationToken)
            .ConfigureAwait(false);

        await context.UserData
            .Where(u => u.ItemId == dupId
                && context.UserData.Any(k => k.ItemId == keeperId && k.UserId == u.UserId && k.CustomDataKey == u.CustomDataKey))
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
        await context.UserData
            .Where(u => u.ItemId == dupId)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.ItemId, keeperId), cancellationToken)
            .ConfigureAwait(false);
    }

    private void DeleteMergedPersons(List<Guid> idsToDelete, CancellationToken cancellationToken)
    {
        // Resolve via LibraryManager so DeleteItemsUnsafeFast can also remove the
        // %MetadataPath%/People/<Letter>/<Name> directories the duplicate stubs left behind.
        // Delete in batches so we never issue one massive delete transaction and progress stays visible.
        _logger.LogInformation("Deleting {Count} duplicate Person BaseItems...", idsToDelete.Count);
        const int deleteBatchSize = 500;
        var deletedSoFar = 0;
        for (var offset = 0; offset < idsToDelete.Count; offset += deleteBatchSize)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var batchIds = idsToDelete.GetRange(offset, Math.Min(deleteBatchSize, idsToDelete.Count - offset));

            var itemsToDelete = batchIds
                .Select(id => _libraryManager.GetItemById(id))
                .Where(item => item is not null)
                .ToList();
            if (itemsToDelete.Count > 0)
            {
                _libraryManager.DeleteItemsUnsafeFast(itemsToDelete!);
            }

            var deletedIds = itemsToDelete.Select(i => i!.Id).ToHashSet();
            var unresolvedIds = batchIds.Where(id => !deletedIds.Contains(id)).ToList();
            if (unresolvedIds.Count > 0)
            {
                _persistenceService.DeleteItem(unresolvedIds);
            }

            deletedSoFar += batchIds.Count;
            _logger.LogInformation("Deleting duplicate Person BaseItems: {Deleted}/{Total}", deletedSoFar, idsToDelete.Count);
        }
    }
}
