#pragma warning disable RS0030 // Do not use banned APIs
#pragma warning disable CA1304 // Specify CultureInfo
#pragma warning disable CA1309 // Use ordinal string comparison
#pragma warning disable CA1311 // Specify a culture or use an invariant version
#pragma warning disable CA1307 // Specify StringComparison for clarity
#pragma warning disable CA1862 // Use the 'StringComparison' method overloads to perform case-insensitive string comparisons

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Linq.Expressions;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.MatchCriteria;
using Jellyfin.Extensions;
using Jellyfin.Server.Implementations.Extensions;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Entities;
using Microsoft.EntityFrameworkCore;
using BaseItemEntity = Jellyfin.Database.Implementations.Entities.BaseItemEntity;

namespace Jellyfin.Server.Implementations.Item;

public sealed partial class BaseItemRepository
{
    private static IQueryable<BaseItemEntity> ApplyAncestryFilters(IQueryable<BaseItemEntity> baseQuery, JellyfinDbContext context, InternalItemsQuery filter)
    {
        if (filter.AncestorIds.Length > 0)
        {
            var ancestorFilter = filter.AncestorIds.OneOrManyExpressionBuilder<AncestorId, Guid>(f => f.ParentItemId);
            baseQuery = baseQuery.Where(e => e.Parents!.AsQueryable().Any(ancestorFilter));
        }

        if (filter.DescendantOfId.HasValue)
        {
            var descendantIds = DescendantQueryHelper.GetAllDescendantIds(context, filter.DescendantOfId.Value);
            baseQuery = baseQuery.Where(e => descendantIds.Contains(e.Id));
        }

        if (filter.LinkedChildAncestorIds.Length > 0)
        {
            // Keep folder-like items (BoxSets, Playlists) whose linked children descend from any of the requested ancestor ids.
            var linkedChildAncestorIds = filter.LinkedChildAncestorIds;
            baseQuery = baseQuery.Where(e => context.LinkedChildren.Any(lc =>
                lc.ParentId == e.Id
                && lc.Child!.Parents!.Any(a => linkedChildAncestorIds.Contains(a.ParentItemId))));
        }

        if (!string.IsNullOrWhiteSpace(filter.AncestorWithPresentationUniqueKey))
        {
            baseQuery = baseQuery
                .Where(e => context.BaseItems.Where(e => e.Id != EF.Constant(PlaceholderId)).Where(f => f.PresentationUniqueKey == filter.AncestorWithPresentationUniqueKey).Any(f => f.Children!.Any(w => w.ItemId == e.Id)));
        }

        if (!string.IsNullOrWhiteSpace(filter.SeriesPresentationUniqueKey))
        {
            baseQuery = baseQuery
                .Where(e => e.SeriesPresentationUniqueKey == filter.SeriesPresentationUniqueKey);
        }

        return baseQuery;
    }

    private static IQueryable<BaseItemEntity> ApplyAiredDuringSeasonFilter(IQueryable<BaseItemEntity> baseQuery, InternalItemsQuery filter)
    {
        if (filter.AiredDuringSeason.HasValue)
        {
            var seasonNumber = filter.AiredDuringSeason.Value;
            if (seasonNumber < 1)
            {
                baseQuery = baseQuery.Where(e => e.ParentIndexNumber == seasonNumber);
            }
            else
            {
                var seasonStr = seasonNumber.ToString(CultureInfo.InvariantCulture);
                baseQuery = baseQuery.Where(e =>
                    e.ParentIndexNumber == seasonNumber
                    || (e.Data != null && (
                        e.Data.Contains("\"AirsAfterSeasonNumber\":" + seasonStr)
                        || e.Data.Contains("\"AirsBeforeSeasonNumber\":" + seasonStr))));
            }
        }

        return baseQuery;
    }

    private static IQueryable<BaseItemEntity> ApplyChapterImageFilters(IQueryable<BaseItemEntity> baseQuery, JellyfinDbContext context, InternalItemsQuery filter)
    {
        if (filter.HasChapterImages.HasValue)
        {
            var hasChapterImages = filter.HasChapterImages.Value;
            var criteria = new HasChapterImages();
            var versionsWithChapterImages = DescendantQueryHelper.GetPrimaryVersionIdsMatching(context, criteria);
            var foldersWithChapterImages = DescendantQueryHelper.GetFolderIdsMatching(context, criteria);
            if (hasChapterImages)
            {
                baseQuery = baseQuery
                    .Where(e =>
                        (!e.IsFolder && (e.Chapters!.Any(f => f.ImagePath != null)
                            || versionsWithChapterImages.Contains(e.Id)))
                        || (e.IsFolder && foldersWithChapterImages.Contains(e.Id)));
            }
            else
            {
                baseQuery = baseQuery
                    .Where(e =>
                        (!e.IsFolder && !e.Chapters!.Any(f => f.ImagePath != null)
                            && !versionsWithChapterImages.Contains(e.Id))
                        || (e.IsFolder && !foldersWithChapterImages.Contains(e.Id)));
            }
        }

        return baseQuery;
    }

    private IQueryable<BaseItemEntity> ApplyIdentityFilters(IQueryable<BaseItemEntity> baseQuery, InternalItemsQuery filter)
    {
        if (filter.ChannelIds.Count > 0)
        {
            baseQuery = baseQuery.Where(e => e.ChannelId != null && filter.ChannelIds.Contains(e.ChannelId.Value));
        }

        if (!filter.ParentId.IsEmpty())
        {
            baseQuery = baseQuery.Where(e => e.ParentId!.Value == filter.ParentId);
        }

        if (!string.IsNullOrWhiteSpace(filter.Path))
        {
            var pathToQuery = GetPathToSave(filter.Path);
            baseQuery = baseQuery.Where(e => e.Path == pathToQuery);
        }

        if (!string.IsNullOrWhiteSpace(filter.PresentationUniqueKey))
        {
            baseQuery = baseQuery.Where(e => e.PresentationUniqueKey == filter.PresentationUniqueKey);
        }

        return baseQuery;
    }

    private IQueryable<BaseItemEntity> ApplyItemTypeFilters(IQueryable<BaseItemEntity> baseQuery, InternalItemsQuery filter, BaseItemKind[] includeTypes)
    {
        if (filter.IncludeItemTypes.Length == 0)
        {
            var excludeTypes = filter.ExcludeItemTypes;
            baseQuery = ApplyExcludedItemTypeFilters(baseQuery, excludeTypes);
        }
        else
        {
            string[] types = includeTypes.Select(f => _itemTypeLookup.BaseItemKindNames.GetValueOrDefault(f)).Where(e => e != null).ToArray()!;
            baseQuery = baseQuery.WhereOneOrMany(types, f => f.Type);
        }

        return baseQuery;
    }

    private IQueryable<BaseItemEntity> ApplyExcludedItemTypeFilters(IQueryable<BaseItemEntity> baseQuery, BaseItemKind[] excludeTypes)
    {
        if (excludeTypes.Length == 1)
        {
            if (_itemTypeLookup.BaseItemKindNames.TryGetValue(excludeTypes[0], out var excludeTypeName))
            {
                baseQuery = baseQuery.Where(e => e.Type != excludeTypeName);
            }
        }
        else if (excludeTypes.Length > 1)
        {
            var excludeTypeName = new List<string>();
            foreach (var excludeType in excludeTypes)
            {
                if (_itemTypeLookup.BaseItemKindNames.TryGetValue(excludeType, out var baseItemKindName))
                {
                    excludeTypeName.Add(baseItemKindName!);
                }
            }

            baseQuery = baseQuery.Where(e => !excludeTypeName.Contains(e.Type));
        }

        return baseQuery;
    }
}
