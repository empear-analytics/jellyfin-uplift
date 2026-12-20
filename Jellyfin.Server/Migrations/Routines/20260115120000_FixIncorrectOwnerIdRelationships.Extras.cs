using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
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
            var counts = ReassignExtra(extra, dirToParent, orphanedExtras.Count, new ExtraCounts(processedExtras, reassignedCount));
            processedExtras = counts.Processed;
            reassignedCount = counts.Reassigned;
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Successfully reassigned {Count} orphaned extras", reassignedCount);
    }

    private ExtraCounts ReassignExtra(BaseItemEntity extra, Dictionary<string, Guid> dirToParent, int total, ExtraCounts current)
    {
        const int extraProgressLogStep = 500;
        var processedExtras = current.Processed;
        var reassignedCount = current.Reassigned;

        if (processedExtras > 0 && processedExtras % extraProgressLogStep == 0)
        {
            _logger.LogInformation("Reassigning orphaned extras: {Processed}/{Total}", processedExtras, total);
        }

        processedExtras++;

        if (string.IsNullOrEmpty(extra.Path))
        {
            return new ExtraCounts(processedExtras, reassignedCount);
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

        return new ExtraCounts(processedExtras, reassignedCount);
    }

    private readonly record struct ExtraCounts(int Processed, int Reassigned);
}
