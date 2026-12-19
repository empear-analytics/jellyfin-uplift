#pragma warning disable RS0030 // Do not use banned APIs

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Extensions;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Playlists;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using BaseItemDto = MediaBrowser.Controller.Entities.BaseItem;
using DbLinkedChildType = Jellyfin.Database.Implementations.Entities.LinkedChildType;
using LinkedChildType = MediaBrowser.Controller.Entities.LinkedChildType;

namespace Jellyfin.Server.Implementations.Item;

public partial class ItemPersistenceService
{
    private void ReplaceAlternateVersions(JellyfinDbContext context, Video video, Dictionary<Guid, List<LinkedChildEntity>> allLinkedChildrenByParent)
    {
        var newLinkedChildren = new List<(Guid ChildId, LinkedChildType Type)>();

        if (video.LocalAlternateVersions.Length > 0)
        {
            var pathsToResolve = video.LocalAlternateVersions.Where(p => !string.IsNullOrEmpty(p)).ToList();
            if (pathsToResolve.Count > 0)
            {
                var pathToIdMap = context.BaseItems
                    .Where(e => e.Path != null && pathsToResolve.Contains(e.Path))
                    .Select(e => new { e.Path, e.Id })
                    .GroupBy(e => e.Path!)
                    .ToDictionary(g => g.Key, g => g.First().Id);

                foreach (var path in pathsToResolve)
                {
                    if (pathToIdMap.TryGetValue(path, out var childId))
                    {
                        newLinkedChildren.Add((childId, LinkedChildType.LocalAlternateVersion));
                    }
                }
            }
        }

        if (video.LinkedAlternateVersions.Length > 0)
        {
            foreach (var linkedChild in video.LinkedAlternateVersions)
            {
                if (linkedChild.ItemId.HasValue && !linkedChild.ItemId.Value.IsEmpty())
                {
                    newLinkedChildren.Add((linkedChild.ItemId.Value, LinkedChildType.LinkedAlternateVersion));
                }
            }
        }

        // Deduplicate; local (file-based) relationships take priority over linked (user-merged)
        // ones, matching the LinkedChildren migration.
        newLinkedChildren = newLinkedChildren
            .GroupBy(c => c.ChildId)
            .Select(g => g.OrderBy(c => c.Type == LinkedChildType.LocalAlternateVersion ? 0 : 1).First())
            .ToList();

        var existingChildIds = AddAlternateVersionLinks(context, video, newLinkedChildren);

        DemoteAlternateVersions(context, video, newLinkedChildren, existingChildIds);

        DeleteOrphanedVersions(context, video, newLinkedChildren, allLinkedChildrenByParent);
    }

    private HashSet<Guid> AddAlternateVersionLinks(JellyfinDbContext context, Video video, List<(Guid ChildId, LinkedChildType Type)> newLinkedChildren)
    {
        var childIdsToCheck = newLinkedChildren.Select(c => c.ChildId).ToList();
        var existingChildIds = childIdsToCheck.Count > 0
            ? context.BaseItems
                .Where(e => childIdsToCheck.Contains(e.Id))
                .Select(e => e.Id)
                .ToHashSet()
            : [];

        var sortOrder = 0;
        foreach (var (childId, childType) in newLinkedChildren)
        {
            if (!existingChildIds.Contains(childId))
            {
                _logger.LogWarning(
                    "Skipping alternate version for video {VideoName} ({VideoId}): child item {ChildId} does not exist in database",
                    video.Name,
                    video.Id,
                    childId);
                continue;
            }

            context.LinkedChildren.Add(new LinkedChildEntity
            {
                ParentId = video.Id,
                ChildId = childId,
                ChildType = (DbLinkedChildType)childType,
                SortOrder = sortOrder
            });

            sortOrder++;
        }

        return existingChildIds;
    }

    private void DemoteAlternateVersions(JellyfinDbContext context, Video video, List<(Guid ChildId, LinkedChildType Type)> newLinkedChildren, HashSet<Guid> existingChildIds)
    {
        var linkedChildIds = newLinkedChildren
            .Select(c => c.ChildId)
            // A video listed among its own versions would be pointed at itself.
            .Where(childId => existingChildIds.Contains(childId) && !childId.Equals(video.Id))
            .Where(childId => !childId.Equals(video.PrimaryVersionId))
            .ToList();
        if (linkedChildIds.Count > 0)
        {
            var demotedChildren = context.BaseItems
                .Where(e => linkedChildIds.Contains(e.Id)
                    && (e.PrimaryVersionId == null || e.PrimaryVersionId != video.Id))
                .ToList();

            foreach (var child in demotedChildren)
            {
                child.PrimaryVersionId = video.Id;

                // Mirrors Video.CreatePresentationUniqueKey, so presentation-key grouping
                // collapses the version onto its primary as well.
                child.PresentationUniqueKey = video.Id.ToString("N", CultureInfo.InvariantCulture);
            }

            if (demotedChildren.Count > 0)
            {
                _logger.LogInformation(
                    "Set PrimaryVersionId on {Count} alternate versions of video {VideoName} ({VideoId})",
                    demotedChildren.Count,
                    video.Name,
                    video.Id);
            }
        }
    }

    private void DeleteOrphanedVersions(JellyfinDbContext context, Video video, List<(Guid ChildId, LinkedChildType Type)> newLinkedChildren, Dictionary<Guid, List<LinkedChildEntity>> allLinkedChildrenByParent)
    {
        // A previously-linked LocalAlternateVersion that is no longer present becomes orphaned;
        var previousLinkedChildren = allLinkedChildrenByParent.GetValueOrDefault(video.Id);
        if (previousLinkedChildren is { Count: > 0 })
        {
            var newChildIds = newLinkedChildren.Select(c => c.ChildId).ToHashSet();
            var orphanedLocalVersionIds = previousLinkedChildren
                .Where(e => e.ChildType == DbLinkedChildType.LocalAlternateVersion && !newChildIds.Contains(e.ChildId))
                .Select(e => e.ChildId)
                .ToList();

            if (orphanedLocalVersionIds.Count > 0)
            {
                var orphanedItems = context.BaseItems
                    .Where(e => orphanedLocalVersionIds.Contains(e.Id) && e.OwnerId == video.Id)
                    .ToList();

                if (orphanedItems.Count > 0)
                {
                    _logger.LogInformation(
                        "Deleting {Count} orphaned LocalAlternateVersion items for video {VideoName} ({VideoId})",
                        orphanedItems.Count,
                        video.Name,
                        video.Id);
                    context.BaseItems.RemoveRange(orphanedItems);
                }
            }
        }
    }
}
