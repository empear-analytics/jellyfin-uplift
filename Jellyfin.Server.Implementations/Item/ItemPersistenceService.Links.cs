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
    private static Dictionary<Guid, List<LinkedChildEntity>> LoadLinkedChildren(JellyfinDbContext context, List<(BaseItemDto Item, List<Guid>? AncestorIds, BaseItemDto TopParent, IEnumerable<string> UserDataKey, List<string> InheritedTags)> tuples)
    {
        var folderIds = tuples
            .Where(t => t.Item is Folder)
            .Select(t => t.Item.Id)
            .ToList();

        var videoIds = tuples
            .Where(t => t.Item is Video)
            .Select(t => t.Item.Id)
            .ToList();

        var allLinkedChildrenByParent = new Dictionary<Guid, List<LinkedChildEntity>>();
        if (folderIds.Count > 0 || videoIds.Count > 0)
        {
            var allParentIds = folderIds.Concat(videoIds).Distinct().ToList();
            var allLinkedChildren = context.LinkedChildren
                .Where(e => allParentIds.Contains(e.ParentId))
                .ToList();

            allLinkedChildrenByParent = allLinkedChildren
                .GroupBy(e => e.ParentId)
                .ToDictionary(g => g.Key, g => g.ToList());
        }

        return allLinkedChildrenByParent;
    }

    private static void RemoveStaleLinks(JellyfinDbContext context, List<(BaseItemDto Item, List<Guid>? AncestorIds, BaseItemDto TopParent, IEnumerable<string> UserDataKey, List<string> InheritedTags)> tuples, Dictionary<Guid, List<LinkedChildEntity>> allLinkedChildrenByParent)
    {
        foreach (var item in tuples)
        {
            // A container that was never hydrated cannot be used to rewrite its links: its empty
            // array means "unknown", so clearing the stored rows would silently empty the item.
            if (item.Item is Folder { LinkedChildrenLoaded: false })
            {
                continue;
            }

            if (item.Item is Folder or Video
                && allLinkedChildrenByParent.TryGetValue(item.Item.Id, out var existingLinks)
                && existingLinks.Count > 0)
            {
                // A video only owns its alternate version links; any other link on that parent is
                // written by the folder branch below and must survive.
                var staleLinks = item.Item is Folder
                    ? existingLinks
                    : existingLinks
                        .Where(e => e.ChildType is DbLinkedChildType.LocalAlternateVersion or DbLinkedChildType.LinkedAlternateVersion)
                        .ToList();

                if (staleLinks.Count > 0)
                {
                    context.LinkedChildren.RemoveRange(staleLinks);
                }
            }
        }
    }

    private static HashSet<Guid> GetKnownChildIds(JellyfinDbContext context, List<(BaseItemDto Item, List<Guid>? AncestorIds, BaseItemDto TopParent, IEnumerable<string> UserDataKey, List<string> InheritedTags)> tuples)
    {
        // A LinkedChild's ItemId is only a cache.
        var cachedChildIds = tuples
            .Select(t => t.Item)
            .OfType<Folder>()
            .Where(f => f.LinkedChildrenLoaded)
            .SelectMany(f => f.LinkedChildren)
            .Where(lc => lc.ItemId.HasValue && !lc.ItemId.Value.IsEmpty())
            .Select(lc => lc.ItemId!.Value)
            .Distinct()
            .ToList();

        var knownChildIds = cachedChildIds.Count > 0
            ? context.BaseItems
                .WhereOneOrMany(cachedChildIds, e => e.Id)
                .Select(e => e.Id)
                .ToHashSet()
            : [];

        return knownChildIds;
    }

    private void AddFolderLinkedChildren(JellyfinDbContext context, BaseItemDto parent, Folder folder, HashSet<Guid> knownChildIds)
    {
#pragma warning disable CS0618 // Type or member is obsolete - legacy path resolution for old data
        var pathsToResolve = folder.LinkedChildren
            .Where(lc => !string.IsNullOrEmpty(lc.Path)
                && (!lc.ItemId.HasValue || lc.ItemId.Value.IsEmpty() || !knownChildIds.Contains(lc.ItemId.Value)))
            .Select(lc => lc.Path)
            .Distinct()
            .ToList();

        var pathToIdMap = pathsToResolve.Count > 0
            ? context.BaseItems
                .Where(e => e.Path != null && pathsToResolve.Contains(e.Path))
                .Select(e => new { e.Path, e.Id })
                .GroupBy(e => e.Path!)
                .ToDictionary(g => g.Key, g => g.First().Id)
            : [];

        var resolvedChildren = new List<(LinkedChild Child, Guid ChildId)>();
        foreach (var linkedChild in folder.LinkedChildren)
        {
            var childItemId = linkedChild.ItemId;
            if (!childItemId.HasValue || childItemId.Value.IsEmpty() || !knownChildIds.Contains(childItemId.Value))
            {
                if (!string.IsNullOrEmpty(linkedChild.Path) && pathToIdMap.TryGetValue(linkedChild.Path, out var resolvedId))
                {
                    childItemId = resolvedId;
                }
                else if (Guid.TryParse(linkedChild.LibraryItemId, out var libraryItemId) && !libraryItemId.IsEmpty())
                {
                    childItemId = libraryItemId;
                }
            }
#pragma warning restore CS0618

            if (childItemId.HasValue && !childItemId.Value.IsEmpty())
            {
                resolvedChildren.Add((linkedChild, childItemId.Value));
            }
        }

        // Playlists may legitimately contain the same item multiple times (e.g. a song repeated
        // in an .m3u file). Every other container type keeps a single entry per child.
        var isPlaylist = folder is Playlist;
        if (!isPlaylist)
        {
            resolvedChildren = resolvedChildren
                .GroupBy(c => c.ChildId)
                .Select(g => g.Last())
                .ToList();
        }

        var childIdsToCheck = resolvedChildren.Select(c => c.ChildId).Distinct().ToList();
        var existingChildIds = childIdsToCheck.Count > 0
            ? context.BaseItems
                .WhereOneOrMany(childIdsToCheck, e => e.Id)
                .Select(e => e.Id)
                .ToHashSet()
            : [];

        var sortOrder = 0;
        foreach (var (linkedChild, childId) in resolvedChildren)
        {
            if (!existingChildIds.Contains(childId))
            {
#pragma warning disable CS0618 // Type or member is obsolete - legacy path is logged for diagnostics
                _logger.LogWarning(
                    "Skipping LinkedChild for parent {ParentName} ({ParentId}): child item {ChildId} (path {ChildPath}) does not exist in database",
                    parent.Name,
                    parent.Id,
                    childId,
                    linkedChild.Path ?? "unknown");
#pragma warning restore CS0618
                continue;
            }

            context.LinkedChildren.Add(new LinkedChildEntity()
            {
                ParentId = parent.Id,
                ChildId = childId,
                ChildType = (DbLinkedChildType)linkedChild.Type,
                SortOrder = sortOrder
            });

            sortOrder++;
        }
    }
}
