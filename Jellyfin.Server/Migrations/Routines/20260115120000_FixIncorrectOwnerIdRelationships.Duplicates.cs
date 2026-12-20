using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Server.Migrations.Routines;

public partial class FixIncorrectOwnerIdRelationships
{
    private async Task RemoveDuplicateItemsAsync(JellyfinDbContext context, CancellationToken cancellationToken)
    {
        // Find all paths that have duplicate entries
        var duplicatePaths = await context.BaseItems
            .Where(b => b.Path != null)
            .GroupBy(b => b.Path)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        if (duplicatePaths.Count == 0)
        {
            _logger.LogInformation("No duplicate items found, skipping duplicate removal.");
            return;
        }

        _logger.LogInformation("Found {Count} paths with duplicate database entries", duplicatePaths.Count);

        // Collect all duplicate IDs to delete in one batch
        var allIdsToDelete = new List<Guid>();
        var processedPaths = 0;
        foreach (var path in duplicatePaths)
        {
            processedPaths = await CollectDuplicateIdsAsync(path, processedPaths, new DuplicateScan(context, allIdsToDelete, duplicatePaths.Count, cancellationToken)).ConfigureAwait(false);
        }

        DeleteDuplicateEntries(allIdsToDelete, cancellationToken);

        _logger.LogInformation("Successfully removed {Count} duplicate database entries", allIdsToDelete.Count);
    }

    private async Task<int> CollectDuplicateIdsAsync(string? path, int processedPaths, DuplicateScan scan)
    {
        const int progressLogStep = 500;
        var context = scan.Context;

        scan.CancellationToken.ThrowIfCancellationRequested();

        if (processedPaths > 0 && processedPaths % progressLogStep == 0)
        {
            _logger.LogInformation("Resolving duplicates: {Processed}/{Total} paths", processedPaths, scan.TotalPaths);
        }

        processedPaths++;

        // Get all items with this path
        var itemsWithPath = await context.BaseItems
            .Where(b => b.Path == path)
            .Select(b => new
            {
                b.Id,
                b.Type,
                b.DateCreated,
                HasOwnedExtras = context.BaseItems.Any(c => c.OwnerId.HasValue && c.OwnerId.Value.Equals(b.Id)),
                HasDirectChildren = context.BaseItems.Any(c => c.ParentId.HasValue && c.ParentId.Value.Equals(b.Id))
            })
            .ToListAsync(scan.CancellationToken)
            .ConfigureAwait(false);

        if (itemsWithPath.Count <= 1)
        {
            return processedPaths;
        }

        // Keep the item that has direct children, then owned extras, then prefer non-Folder types, then newest
        var itemToKeep = itemsWithPath
            .OrderByDescending(i => i.HasDirectChildren)
            .ThenByDescending(i => i.HasOwnedExtras)
            .ThenByDescending(i => i.Type != "MediaBrowser.Controller.Entities.Folder")
            .ThenByDescending(i => i.DateCreated)
            .First();
        if (itemToKeep is null)
        {
            return processedPaths;
        }

        scan.AllIdsToDelete.AddRange(itemsWithPath.Where(i => !i.Id.Equals(itemToKeep.Id)).Select(i => i.Id));

        return processedPaths;
    }

    private void DeleteDuplicateEntries(List<Guid> allIdsToDelete, CancellationToken cancellationToken)
    {
        if (allIdsToDelete.Count > 0)
        {
            _logger.LogInformation("Deleting {Count} duplicate database entries...", allIdsToDelete.Count);

            // Delete in batches so progress is visible (item resolution and deletion can take a
            // long time on large libraries) and so we never issue one massive delete transaction.
            const int deleteBatchSize = 500;
            var deletedSoFar = 0;
            for (var offset = 0; offset < allIdsToDelete.Count; offset += deleteBatchSize)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var batchIds = allIdsToDelete.GetRange(offset, Math.Min(deleteBatchSize, allIdsToDelete.Count - offset));

                // Resolve items for metadata path cleanup, then delete this batch
                var itemsToDelete = batchIds
                    .Select(id => _libraryManager.GetItemById(id))
                    .Where(item => item is not null)
                    .ToList();
                if (itemsToDelete.Count > 0)
                {
                    _libraryManager.DeleteItemsUnsafeFast(itemsToDelete!);
                }

                // Fall back to direct DB deletion for any items that couldn't be resolved via LibraryManager
                var deletedIds = itemsToDelete.Select(i => i!.Id).ToHashSet();
                var unresolvedIds = batchIds.Where(id => !deletedIds.Contains(id)).ToList();
                if (unresolvedIds.Count > 0)
                {
                    _persistenceService.DeleteItem(unresolvedIds);
                }

                deletedSoFar += batchIds.Count;
                _logger.LogInformation("Deleting duplicates: {Deleted}/{Total} items", deletedSoFar, allIdsToDelete.Count);
            }
        }
    }

    private readonly record struct DuplicateScan(JellyfinDbContext Context, List<Guid> AllIdsToDelete, int TotalPaths, CancellationToken CancellationToken);
}
