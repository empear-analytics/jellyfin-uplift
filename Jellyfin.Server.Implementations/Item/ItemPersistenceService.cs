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

/// <summary>
/// Handles item persistence operations (save, delete, update).
/// </summary>
public class ItemPersistenceService : IItemPersistenceService
{
    private readonly IDbContextFactory<JellyfinDbContext> _dbProvider;
    private readonly IServerApplicationHost _appHost;
    private readonly ILogger<ItemPersistenceService> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="ItemPersistenceService"/> class.
    /// </summary>
    /// <param name="dbProvider">The database context factory.</param>
    /// <param name="appHost">The application host.</param>
    /// <param name="logger">The logger.</param>
    public ItemPersistenceService(
        IDbContextFactory<JellyfinDbContext> dbProvider,
        IServerApplicationHost appHost,
        ILogger<ItemPersistenceService> logger)
    {
        _dbProvider = dbProvider;
        _appHost = appHost;
        _logger = logger;
    }

    /// <inheritdoc />
    public void DeleteItem(params IReadOnlyList<Guid> ids)
    {
        if (IsInvalidDeleteIdList(ids))
        {
            throw new ArgumentException("Guid can't be empty or the placeholder id.", nameof(ids));
        }

        using var context = _dbProvider.CreateDbContext();
        using var transaction = context.Database.BeginTransaction();

        var date = (DateTime?)DateTime.UtcNow;

        var descendantIds = CollectDescendantIds(context, ids);

        var relatedItems = descendantIds.ToArray();

        MoveUserDataToPlaceholder(context, relatedItems, date);

        DeleteRelatedRows(context, relatedItems);
        context.SaveChanges();
        transaction.Commit();
    }

    private static HashSet<Guid> CollectDescendantIds(JellyfinDbContext context, IReadOnlyList<Guid> ids)
    {
        var descendantIds = DescendantQueryHelper.GetOwnedDescendantIdsBatch(context, ids);
        foreach (var id in ids)
        {
            descendantIds.Add(id);
        }

        // Use WhereOneOrMany instead of a raw HashSet.Contains so large id sets are bound as a
        // single parameter (json_each) rather than one SQL variable per id, which would otherwise
        // overflow SQLite's variable limit when deleting many items at once (e.g. migrations).
        var frontier = descendantIds.ToArray();
        while (frontier.Length > 0)
        {
            var ownedIds = context.BaseItems
                .Where(e => e.OwnerId.HasValue)
                .WhereOneOrMany(frontier, e => e.OwnerId!.Value)
                .Select(e => e.Id)
                .ToArray();

            var childIds = context.BaseItems
                .Where(e => e.ParentId.HasValue)
                .WhereOneOrMany(frontier, e => e.ParentId!.Value)
                .Select(e => e.Id)
                .ToArray();

            // Only ids that were not already known become the next frontier, so ownership cycles
            // terminate instead of looping forever.
            frontier = [.. ownedIds.Concat(childIds).Where(e => descendantIds.Add(e))];
        }

        return descendantIds;
    }

    private static void MoveUserDataToPlaceholder(JellyfinDbContext context, Guid[] relatedItems, DateTime? date)
    {
        // When batch-deleting, multiple items may have UserData for the same (UserId, CustomDataKey).
        // Moving all of them to PlaceholderId would violate the UNIQUE constraint.
        // Deduplicate by loading keys client-side, keeping the best row per group.
        var batchUserData = context.UserData.WhereOneOrMany(relatedItems, e => e.ItemId);

        var allRows = batchUserData
            .Select(ud => new { ud.ItemId, ud.UserId, ud.CustomDataKey, ud.LastPlayedDate, ud.PlayCount })
            .ToList();

        var duplicateRows = allRows
            .GroupBy(ud => new { ud.UserId, ud.CustomDataKey })
            .Where(g => g.Count() > 1)
            .SelectMany(g => g
                .OrderByDescending(ud => ud.LastPlayedDate)
                .ThenByDescending(ud => ud.PlayCount)
                .Skip(1))
            .ToList();

        foreach (var dup in duplicateRows)
        {
            context.UserData
                .Where(ud => ud.ItemId == dup.ItemId && ud.UserId == dup.UserId && ud.CustomDataKey == dup.CustomDataKey)
                .ExecuteDelete();
        }

        // Delete existing placeholder rows that would conflict with the incoming ones
        context.UserData
            .Join(
                batchUserData,
                placeholder => new { placeholder.UserId, placeholder.CustomDataKey },
                userData => new { userData.UserId, userData.CustomDataKey },
                (placeholder, userData) => placeholder)
            .Where(e => e.ItemId == BaseItemRepository.PlaceholderId)
            .ExecuteDelete();

        batchUserData
            .ExecuteUpdate(e => e
                .SetProperty(f => f.RetentionDate, date)
                .SetProperty(f => f.ItemId, BaseItemRepository.PlaceholderId));
    }

    private static void DeleteRelatedRows(JellyfinDbContext context, Guid[] relatedItems)
    {
        context.AncestorIds.WhereOneOrMany(relatedItems, e => e.ItemId).ExecuteDelete();
        context.AncestorIds.WhereOneOrMany(relatedItems, e => e.ParentItemId).ExecuteDelete();
        context.AttachmentStreamInfos.WhereOneOrMany(relatedItems, e => e.ItemId).ExecuteDelete();
        context.BaseItemImageInfos.WhereOneOrMany(relatedItems, e => e.ItemId).ExecuteDelete();
        context.BaseItemMetadataFields.WhereOneOrMany(relatedItems, e => e.ItemId).ExecuteDelete();
        context.BaseItemProviders.WhereOneOrMany(relatedItems, e => e.ItemId).ExecuteDelete();
        context.BaseItemTrailerTypes.WhereOneOrMany(relatedItems, e => e.ItemId).ExecuteDelete();
        context.Chapters.WhereOneOrMany(relatedItems, e => e.ItemId).ExecuteDelete();
        context.CustomItemDisplayPreferences.WhereOneOrMany(relatedItems, e => e.ItemId).ExecuteDelete();
        context.ItemDisplayPreferences.WhereOneOrMany(relatedItems, e => e.ItemId).ExecuteDelete();
        context.ItemValuesMap.WhereOneOrMany(relatedItems, e => e.ItemId).ExecuteDelete();
        context.LinkedChildren.WhereOneOrMany(relatedItems, e => e.ParentId).ExecuteDelete();
        context.LinkedChildren.WhereOneOrMany(relatedItems, e => e.ChildId).ExecuteDelete();
        var peopleIds = context.PeopleBaseItemMap.WhereOneOrMany(relatedItems, e => e.ItemId).Select(f => f.PeopleId).Distinct().ToArray();
        context.BaseItems.WhereOneOrMany(relatedItems, e => e.Id).ExecuteDelete();
        context.ItemValues.Where(e => !e.BaseItemsMap!.Any()).ExecuteDelete();
        context.KeyframeData.WhereOneOrMany(relatedItems, e => e.ItemId).ExecuteDelete();
        context.MediaSegments.WhereOneOrMany(relatedItems, e => e.ItemId).ExecuteDelete();
        context.MediaStreamInfos.WhereOneOrMany(relatedItems, e => e.ItemId).ExecuteDelete();
        context.PeopleBaseItemMap.WhereOneOrMany(relatedItems, e => e.ItemId).ExecuteDelete();
        context.Peoples.WhereOneOrMany(peopleIds, e => e.Id).Where(e => !e.BaseItems!.Any()).ExecuteDelete();
        context.TrickplayInfos.WhereOneOrMany(relatedItems, e => e.ItemId).ExecuteDelete();
    }

    /// <inheritdoc />
    public void UpdateInheritedValues()
    {
        using var context = _dbProvider.CreateDbContext();
        using var transaction = context.Database.BeginTransaction();

        context.ItemValuesMap.Where(e => e.ItemValue.Type == ItemValueType.InheritedTags).ExecuteDelete();
        context.SaveChanges();

        transaction.Commit();
    }

    /// <inheritdoc />
    public void SaveItems(IReadOnlyList<BaseItemDto> items, CancellationToken cancellationToken)
    {
        UpdateOrInsertItems(items, cancellationToken);
    }

    /// <inheritdoc />
    public async Task SaveImagesAsync(BaseItem item, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);

        var images = item.ImageInfos.Select(e => BaseItemMapper.MapImageToEntity(item.Id, e)).ToArray();

        var context = await _dbProvider.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (context.ConfigureAwait(false))
        {
            await context.BaseItemImageInfos
                .Where(e => e.ItemId == item.Id)
                .ExecuteDeleteAsync(cancellationToken)
                .ConfigureAwait(false);

            await context.BaseItemImageInfos
                .AddRangeAsync(images, cancellationToken)
                .ConfigureAwait(false);

            try
            {
                await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (DbUpdateException)
            {
                // Checking that the item exists before writing leaves a gap a scan can delete it
                // through, turning the insert into a foreign key violation that fails the whole
                // refresh instead of the no-op intended here. Let the insert be the check: it is the
                // only point at which the answer cannot go stale. Nothing is orphaned by the delete
                // above, because deleting the item cascades to its images anyway.
                if (await context.BaseItems
                    .AnyAsync(bi => bi.Id == item.Id, cancellationToken)
                    .ConfigureAwait(false))
                {
                    throw;
                }

                _logger.LogWarning("Unable to save ImageInfo for non existing BaseItem {ItemId}", item.Id);
            }
        }
    }

    /// <inheritdoc />
    public async Task ReattachUserDataAsync(BaseItemDto item, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(item);
        cancellationToken.ThrowIfCancellationRequested();

        var dbContext = await _dbProvider.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        await using (dbContext.ConfigureAwait(false))
        {
            var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await using (transaction.ConfigureAwait(false))
            {
                var userKeys = item.GetUserDataKeys().Distinct().ToList();

                var detached = await dbContext.UserData
                    .Where(e => e.ItemId == BaseItemRepository.PlaceholderId)
                    .Where(e => userKeys.Contains(e.CustomDataKey))
                    .ToListAsync(cancellationToken)
                    .ConfigureAwait(false);

                if (detached.Count > 0)
                {
                    await ReconcileUserDataAsync(dbContext, new UserDataReconcileParts(item, userKeys, detached), cancellationToken).ConfigureAwait(false);
                }

                item.UserData = await dbContext.UserData
                    .AsNoTracking()
                    .Where(e => e.ItemId == item.Id)
                    .ToArrayAsync(cancellationToken)
                    .ConfigureAwait(false);

                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static async Task ReconcileUserDataAsync(
        JellyfinDbContext dbContext,
        UserDataReconcileParts parts,
        CancellationToken cancellationToken)
    {
        var existing = await dbContext.UserData
            .Where(e => e.ItemId == parts.Item.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        // Keys the item no longer reports are carried over: they may only be missing mid-refresh.
        var winners = parts.Detached.Concat(existing)
            .GroupBy(e => e.UserId)
            .Select(g => (
                Winner: g
                    .OrderByDescending(e => e.LastPlayedDate)
                    .ThenByDescending(e => e.PlayCount)
                    .ThenByDescending(e => e.PlaybackPositionTicks)
                    .First(),
                Keys: parts.UserKeys.Union(g.Select(e => e.CustomDataKey)).ToList()))
            .ToList();

        dbContext.UserData.RemoveRange(parts.Detached);
        dbContext.UserData.RemoveRange(existing);
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        foreach (var (winner, keys) in winners)
        {
            foreach (var key in keys)
            {
                dbContext.UserData.Add(new UserData
                {
                    ItemId = parts.Item.Id,
                    Item = null,
                    UserId = winner.UserId,
                    User = null,
                    CustomDataKey = key,
                    RetentionDate = null,
                    AudioStreamIndex = winner.AudioStreamIndex,
                    IsFavorite = winner.IsFavorite,
                    LastPlayedDate = winner.LastPlayedDate,
                    Likes = winner.Likes,
                    PlaybackPositionTicks = winner.PlaybackPositionTicks,
                    PlayCount = winner.PlayCount,
                    Played = winner.Played,
                    Rating = winner.Rating,
                    SubtitleStreamIndex = winner.SubtitleStreamIndex
                });
            }
        }

        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    private void UpdateOrInsertItems(IReadOnlyList<BaseItemDto> items, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(items);
        cancellationToken.ThrowIfCancellationRequested();

        var tuples = new List<(BaseItemDto Item, List<Guid>? AncestorIds, BaseItemDto TopParent, IEnumerable<string> UserDataKey, List<string> InheritedTags)>();
        foreach (var item in items.GroupBy(e => e.Id).Select(e => e.Last()).Where(e => e.Id != BaseItemRepository.PlaceholderId))
        {
            var ancestorIds = item.SupportsAncestors ?
                item.GetAncestorIds().Distinct().ToList() :
                null;

            var topParent = item.GetTopParent();

            var userdataKey = item.GetUserDataKeys();
            var inheritedTags = item.GetInheritedTags();

            tuples.Add((item, ancestorIds, topParent, userdataKey, inheritedTags));
        }

        using var context = _dbProvider.CreateDbContext();
        using var transaction = context.Database.BeginTransaction();

        var ids = tuples.Select(f => f.Item.Id).ToArray();
        var existingItems = context.BaseItems.WhereOneOrMany(ids, e => e.Id).Select(f => f.Id).ToHashSet();

        AddOrUpdateBaseItems(context, tuples, existingItems);

        SyncItemValues(context, tuples, ids);

        SyncAncestorIds(context, tuples);

        // Owned rows of updated items are rewritten wholesale; cleared in one statement per table.
        if (existingItems.Count > 0)
        {
            var updatedIds = existingItems.ToArray();
            context.BaseItemProviders.WhereOneOrMany(updatedIds, e => e.ItemId).ExecuteDelete();
            context.BaseItemImageInfos.WhereOneOrMany(updatedIds, e => e.ItemId).ExecuteDelete();
            context.BaseItemMetadataFields.WhereOneOrMany(updatedIds, e => e.ItemId).ExecuteDelete();
        }

        context.SaveChanges();

        var allLinkedChildrenByParent = LoadLinkedChildrenByParent(context, tuples);

        RemoveStaleLinkedChildren(context, tuples, allLinkedChildrenByParent);

        context.SaveChanges();

        var knownChildIds = LoadKnownChildIds(context, tuples);

        foreach (var item in tuples)
        {
            if (item.Item is Folder { LinkedChildrenLoaded: true } folder && folder.LinkedChildren.Length > 0)
            {
                AddFolderLinkedChildren(context, item.Item, folder, knownChildIds);
            }

            if (item.Item is Video video)
            {
                AddVideoLinkedChildren(context, video, allLinkedChildrenByParent);
            }
        }

        context.SaveChanges();
        transaction.Commit();
    }

    private void AddOrUpdateBaseItems(JellyfinDbContext context, List<(BaseItemDto Item, List<Guid>? AncestorIds, BaseItemDto TopParent, IEnumerable<string> UserDataKey, List<string> InheritedTags)> tuples, HashSet<Guid> existingItems)
    {
        foreach (var item in tuples)
        {
            var entity = BaseItemMapper.Map(item.Item, _appHost);
            entity.TopParentId = item.TopParent?.Id;

            if (!existingItems.Contains(entity.Id))
            {
                context.BaseItems.Add(entity);
            }
            else
            {
                if (entity.Images is { Count: > 0 })
                {
                    context.BaseItemImageInfos.AddRange(entity.Images);
                }

                if (entity.LockedFields is { Count: > 0 })
                {
                    context.BaseItemMetadataFields.AddRange(entity.LockedFields);
                }

                context.BaseItems.Attach(entity).State = EntityState.Modified;
            }
        }
    }

    private static void SyncItemValues(JellyfinDbContext context, List<(BaseItemDto Item, List<Guid>? AncestorIds, BaseItemDto TopParent, IEnumerable<string> UserDataKey, List<string> InheritedTags)> tuples, Guid[] ids)
    {
        var itemValueMaps = tuples
            .Select(e => (e.Item, Values: GetItemValuesToSave(e.Item, e.InheritedTags)))
            .ToArray();
        var allListedItemValues = itemValueMaps
            .SelectMany(f => f.Values)
            .Distinct()
            .ToArray();

        var types = allListedItemValues.Select(e => e.MagicNumber).Distinct().ToArray();
        var values = allListedItemValues.Select(e => e.Value).Distinct().ToArray();
        var allListedItemValuesSet = allListedItemValues.ToHashSet();

        var existingValues = context.ItemValues
            .Where(e => types.Contains(e.Type) && values.Contains(e.Value))
            .AsEnumerable()
            .Where(e => allListedItemValuesSet.Contains((e.Type, e.Value)))
            .ToArray();
        var missingItemValues = allListedItemValues.Except(existingValues.Select(f => (MagicNumber: f.Type, f.Value))).Select(f => new ItemValue()
        {
            CleanValue = f.Value.GetCleanValue(),
            ItemValueId = Guid.NewGuid(),
            Type = f.MagicNumber,
            Value = f.Value
        }).ToArray();
        context.ItemValues.AddRange(missingItemValues);

        var itemValuesStore = existingValues
            .Concat(missingItemValues)
            .ToDictionary(e => (e.Type, e.Value));
        var valueMap = itemValueMaps
            .Select(f => (f.Item, Values: f.Values.Select(e => itemValuesStore[(e.MagicNumber, e.Value)]).DistinctBy(e => e.ItemValueId).ToArray()))
            .ToArray();

        var mappedValues = context.ItemValuesMap.WhereOneOrMany(ids, e => e.ItemId).ToList();

        foreach (var item in valueMap)
        {
            var itemMappedValues = mappedValues.Where(e => e.ItemId == item.Item.Id).ToList();
            foreach (var itemValue in item.Values)
            {
                var existingItem = itemMappedValues.FirstOrDefault(f => f.ItemValueId == itemValue.ItemValueId);
                if (existingItem is null)
                {
                    context.ItemValuesMap.Add(new ItemValueMap()
                    {
                        Item = null!,
                        ItemId = item.Item.Id,
                        ItemValue = null!,
                        ItemValueId = itemValue.ItemValueId
                    });
                }
                else
                {
                    itemMappedValues.Remove(existingItem);
                }
            }

            context.ItemValuesMap.RemoveRange(itemMappedValues);
        }
    }

    private static void SyncAncestorIds(JellyfinDbContext context, List<(BaseItemDto Item, List<Guid>? AncestorIds, BaseItemDto TopParent, IEnumerable<string> UserDataKey, List<string> InheritedTags)> tuples)
    {
        var itemsWithAncestors = tuples
            .Where(t => t.Item.SupportsAncestors && t.AncestorIds != null)
            .Select(t => t.Item.Id)
            .ToList();

        var allExistingAncestorIds = itemsWithAncestors.Count > 0
            ? context.AncestorIds
                .Where(e => itemsWithAncestors.Contains(e.ItemId))
                .ToList()
                .GroupBy(e => e.ItemId)
                .ToDictionary(g => g.Key, g => g.ToList())
            : new Dictionary<Guid, List<AncestorId>>();

        var allRequestedAncestorIds = tuples
            .Where(t => t.Item.SupportsAncestors && t.AncestorIds != null)
            .SelectMany(t => t.AncestorIds!)
            .Distinct()
            .ToList();

        var validAncestorIdsSet = allRequestedAncestorIds.Count > 0
            ? context.BaseItems
                .Where(e => allRequestedAncestorIds.Contains(e.Id))
                .Select(f => f.Id)
                .ToHashSet()
            : new HashSet<Guid>();

        foreach (var item in tuples)
        {
            if (item.Item.SupportsAncestors && item.AncestorIds != null)
            {
                var existingAncestorIds = allExistingAncestorIds.GetValueOrDefault(item.Item.Id) ?? new List<AncestorId>();
                var validAncestorIds = item.AncestorIds.Where(id => validAncestorIdsSet.Contains(id)).ToArray();
                foreach (var ancestorId in validAncestorIds)
                {
                    var existingAncestorId = existingAncestorIds.FirstOrDefault(e => e.ParentItemId == ancestorId);
                    if (existingAncestorId is null)
                    {
                        context.AncestorIds.Add(new AncestorId()
                        {
                            ParentItemId = ancestorId,
                            ItemId = item.Item.Id,
                            Item = null!,
                            ParentItem = null!
                        });
                    }
                    else
                    {
                        existingAncestorIds.Remove(existingAncestorId);
                    }
                }

                context.AncestorIds.RemoveRange(existingAncestorIds);
            }
        }
    }

    private static Dictionary<Guid, List<LinkedChildEntity>> LoadLinkedChildrenByParent(JellyfinDbContext context, List<(BaseItemDto Item, List<Guid>? AncestorIds, BaseItemDto TopParent, IEnumerable<string> UserDataKey, List<string> InheritedTags)> tuples)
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

    private static void RemoveStaleLinkedChildren(JellyfinDbContext context, List<(BaseItemDto Item, List<Guid>? AncestorIds, BaseItemDto TopParent, IEnumerable<string> UserDataKey, List<string> InheritedTags)> tuples, Dictionary<Guid, List<LinkedChildEntity>> allLinkedChildrenByParent)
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

    private static HashSet<Guid> LoadKnownChildIds(JellyfinDbContext context, List<(BaseItemDto Item, List<Guid>? AncestorIds, BaseItemDto TopParent, IEnumerable<string> UserDataKey, List<string> InheritedTags)> tuples)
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

    private void AddFolderLinkedChildren(JellyfinDbContext context, BaseItemDto item, Folder folder, HashSet<Guid> knownChildIds)
    {
        var resolvedChildren = ResolveLinkedChildren(context, folder, knownChildIds);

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

        AddLinkedChildEntities(context, item, resolvedChildren);
    }

    private void AddVideoLinkedChildren(JellyfinDbContext context, Video video, Dictionary<Guid, List<LinkedChildEntity>> allLinkedChildrenByParent)
    {
        var newLinkedChildren = CollectAlternateVersionChildren(context, video);

        var existingChildIds = LoadExistingChildIds(context, newLinkedChildren);

        AddAlternateVersionLinks(context, video, newLinkedChildren, existingChildIds);

        DemoteLinkedChildren(context, video, newLinkedChildren, existingChildIds);

        DeleteOrphanedLocalVersions(context, video, newLinkedChildren, allLinkedChildrenByParent);
    }

    private static List<(Guid ChildId, LinkedChildType Type)> CollectAlternateVersionChildren(JellyfinDbContext context, Video video)
    {
        var newLinkedChildren = new List<(Guid ChildId, LinkedChildType Type)>();

        AddLocalAlternateVersions(context, video, newLinkedChildren);

        AddLinkedAlternateVersions(video, newLinkedChildren);

        // Deduplicate; local (file-based) relationships take priority over linked (user-merged)
        // ones, matching the LinkedChildren migration.
        newLinkedChildren = newLinkedChildren
            .GroupBy(c => c.ChildId)
            .Select(g => g.OrderBy(c => c.Type == LinkedChildType.LocalAlternateVersion ? 0 : 1).First())
            .ToList();

        return newLinkedChildren;
    }

    private static HashSet<Guid> LoadExistingChildIds(JellyfinDbContext context, List<(Guid ChildId, LinkedChildType Type)> newLinkedChildren)
    {
        var childIdsToCheck = newLinkedChildren.Select(c => c.ChildId).ToList();
        var existingChildIds = childIdsToCheck.Count > 0
            ? context.BaseItems
                .Where(e => childIdsToCheck.Contains(e.Id))
                .Select(e => e.Id)
                .ToHashSet()
            : [];

        return existingChildIds;
    }

    private void AddAlternateVersionLinks(JellyfinDbContext context, Video video, List<(Guid ChildId, LinkedChildType Type)> newLinkedChildren, HashSet<Guid> existingChildIds)
    {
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
    }

    private void DemoteLinkedChildren(JellyfinDbContext context, Video video, List<(Guid ChildId, LinkedChildType Type)> newLinkedChildren, HashSet<Guid> existingChildIds)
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

    private void DeleteOrphanedLocalVersions(JellyfinDbContext context, Video video, List<(Guid ChildId, LinkedChildType Type)> newLinkedChildren, Dictionary<Guid, List<LinkedChildEntity>> allLinkedChildrenByParent)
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

    private static List<(LinkedChild Child, Guid ChildId)> ResolveLinkedChildren(JellyfinDbContext context, Folder folder, HashSet<Guid> knownChildIds)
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
            var childItemId = ResolveChildItemId(linkedChild, knownChildIds, pathToIdMap);
#pragma warning restore CS0618

            if (childItemId.HasValue && !childItemId.Value.IsEmpty())
            {
                resolvedChildren.Add((linkedChild, childItemId.Value));
            }
        }

        return resolvedChildren;
    }

    private void AddLinkedChildEntities(JellyfinDbContext context, BaseItemDto item, List<(LinkedChild Child, Guid ChildId)> resolvedChildren)
    {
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
                    item.Name,
                    item.Id,
                    childId,
                    linkedChild.Path ?? "unknown");
#pragma warning restore CS0618
                continue;
            }

            context.LinkedChildren.Add(new LinkedChildEntity()
            {
                ParentId = item.Id,
                ChildId = childId,
                ChildType = (DbLinkedChildType)linkedChild.Type,
                SortOrder = sortOrder
            });

            sortOrder++;
        }
    }

    private static Guid? ResolveChildItemId(LinkedChild linkedChild, HashSet<Guid> knownChildIds, Dictionary<string, Guid> pathToIdMap)
    {
#pragma warning disable CS0618 // Type or member is obsolete - legacy path resolution for old data
        var childItemId = linkedChild.ItemId;
        if (IsUnknownChildId(childItemId, knownChildIds))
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

        return childItemId;
    }

    private static void AddLocalAlternateVersions(JellyfinDbContext context, Video video, List<(Guid ChildId, LinkedChildType Type)> newLinkedChildren)
    {
        if (video.LocalAlternateVersions.Length <= 0)
        {
            return;
        }

        var pathsToResolve = video.LocalAlternateVersions.Where(p => !string.IsNullOrEmpty(p)).ToList();
        if (pathsToResolve.Count <= 0)
        {
            return;
        }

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

    private static void AddLinkedAlternateVersions(Video video, List<(Guid ChildId, LinkedChildType Type)> newLinkedChildren)
    {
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
    }

    private static bool IsInvalidDeleteIdList(IReadOnlyList<Guid> ids)
    {
        return ids is null || ids.Count == 0 || ids.Any(f => f.Equals(BaseItemRepository.PlaceholderId));
    }

    private static bool IsUnknownChildId(Guid? childItemId, HashSet<Guid> knownChildIds)
    {
        return !childItemId.HasValue || childItemId.Value.IsEmpty() || !knownChildIds.Contains(childItemId.Value);
    }

    private static List<(ItemValueType MagicNumber, string Value)> GetItemValuesToSave(BaseItemDto item, List<string> inheritedTags)
    {
        var list = new List<(ItemValueType, string)>();

        if (item is IHasArtist hasArtist)
        {
            list.AddRange(hasArtist.Artists.Select(i => ((ItemValueType)0, i)));
        }

        if (item is IHasAlbumArtist hasAlbumArtist)
        {
            list.AddRange(hasAlbumArtist.AlbumArtists.Select(i => (ItemValueType.AlbumArtist, i)));
        }

        list.AddRange(item.Genres.Select(i => (ItemValueType.Genre, i)));
        list.AddRange(item.Studios.Select(i => (ItemValueType.Studios, i)));
        list.AddRange(item.Tags.Select(i => (ItemValueType.Tags, i)));

        list.AddRange(inheritedTags.Select(i => (ItemValueType.InheritedTags, i)));

        list.RemoveAll(i => string.IsNullOrWhiteSpace(i.Item2));

        return list;
    }

    private readonly record struct UserDataReconcileParts(BaseItemDto Item, IReadOnlyList<string> UserKeys, List<UserData> Detached);
}
