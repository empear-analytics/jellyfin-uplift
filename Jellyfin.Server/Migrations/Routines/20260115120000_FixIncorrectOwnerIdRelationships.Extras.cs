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
    private async Task ReassignOrphanedExtrasAsync(JellyfinDbContext context, CancellationToken cancellationToken)
    {
        // Find extras whose parent was deleted during duplicate removal
        var orphanedExtras = await context.BaseItems
            .Where(b => b.ExtraType != null && b.ExtraType != 0 && b.OwnerId.HasValue)
            .Where(b => !context.BaseItems.Any(parent => parent.Id.Equals(b.OwnerId!.Value)))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        if (orphanedExtras.Count == 0)
        {
            _logger.LogInformation("No orphaned extras found, skipping reassignment.");
            return;
        }

        _logger.LogInformation("Found {Count} orphaned extras to reassign", orphanedExtras.Count);
        const int extraProgressLogStep = 500;

        // Build a lookup of directory -> first video/movie item for parent resolution
        var extraDirectories = orphanedExtras
            .Where(e => !string.IsNullOrEmpty(e.Path))
            .Select(e => System.IO.Path.GetDirectoryName(e.Path))
            .Where(d => !string.IsNullOrEmpty(d))
            .Distinct()
            .ToList();

        // Load all potential parent video/movies with paths in one query
        var videoTypes = new[]
        {
            "MediaBrowser.Controller.Entities.Video",
            "MediaBrowser.Controller.Entities.Movies.Movie"
        };
        var potentialParents = await context.BaseItems
            .Where(b => b.Path != null && videoTypes.Contains(b.Type))
            .Select(b => new { b.Id, b.Path })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        // Build directory -> parent ID mapping
        var dirToParent = new Dictionary<string, Guid>();
        foreach (var dir in extraDirectories)
        {
            var parent = potentialParents
                .Where(p => p.Path!.StartsWith(dir!, StringComparison.OrdinalIgnoreCase))
                .OrderBy(p => p.Id)
                .FirstOrDefault();
            if (parent is not null)
            {
                dirToParent[dir!] = parent.Id;
            }
        }

        var reassignedCount = 0;
        var processedExtras = 0;
        foreach (var extra in orphanedExtras)
        {
            if (processedExtras > 0 && processedExtras % extraProgressLogStep == 0)
            {
                _logger.LogInformation("Reassigning orphaned extras: {Processed}/{Total}", processedExtras, orphanedExtras.Count);
            }

            processedExtras++;

            if (string.IsNullOrEmpty(extra.Path))
            {
                continue;
            }

            var extraDirectory = System.IO.Path.GetDirectoryName(extra.Path);
            if (!string.IsNullOrEmpty(extraDirectory) && dirToParent.TryGetValue(extraDirectory, out var parentId))
            {
                extra.OwnerId = parentId;
                reassignedCount++;
            }
            else
            {
                extra.OwnerId = null;
            }
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Successfully reassigned {Count} orphaned extras", reassignedCount);
    }
}
