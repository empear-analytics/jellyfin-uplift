#pragma warning disable RS0030 // Do not use banned APIs

using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Persistence;
using Microsoft.EntityFrameworkCore;
using BaseItemDto = MediaBrowser.Controller.Entities.BaseItem;

namespace Jellyfin.Server.Implementations.Item;

public partial class NextUpService
{
    private Dictionary<string, Guid> GetLastWatchedInfo(NextUpScope scope)
    {
        var lastWatchedBase = scope.Context.BaseItems
            .AsNoTracking()
            .Where(e => e.Type == scope.EpisodeTypeName)
            .Where(e => e.SeriesPresentationUniqueKey != null && scope.SeriesKeys.Contains(e.SeriesPresentationUniqueKey))
            .Where(e => e.ParentIndexNumber != 0)
            .Where(DescendantQueryHelper.IsPlayedBy(scope.UserId));
        lastWatchedBase = _queryHelpers.ApplyAccessFiltering(scope.Context, lastWatchedBase, scope.Filter);

        // Use lightweight projection + client-side dedup to avoid the correlated scalar subquery
        // per group that EF generates for GroupBy+OrderByDescending+FirstOrDefault.
        var allPlayedLite = lastWatchedBase
            .Select(e => new
            {
                e.Id,
                e.SeriesPresentationUniqueKey,
                e.ParentIndexNumber,
                e.IndexNumber
            })
            .ToList();

        var lastWatchedInfo = allPlayedLite
            .OrderByDescending(e => e.ParentIndexNumber)
            .ThenByDescending(e => e.IndexNumber)
            .DistinctBy(e => e.SeriesPresentationUniqueKey)
            .ToDictionary(e => e.SeriesPresentationUniqueKey!, e => e.Id);

        return lastWatchedInfo;
    }

    private Dictionary<Guid, BaseItemEntity> GetNextEpisodes(NextUpScope scope, HashSet<Guid> nextEpisodeIds)
    {
        var nextEpisodes = new Dictionary<Guid, BaseItemEntity>();
        if (nextEpisodeIds.Count > 0)
        {
            var nextQuery = scope.Context.BaseItems.AsNoTracking().Where(e => nextEpisodeIds.Contains(e.Id));
            nextQuery = _queryHelpers.ApplyNavigations(nextQuery, scope.Filter).AsSingleQuery();
            nextEpisodes = nextQuery.ToDictionary(e => e.Id);
        }

        return nextEpisodes;
    }

    private static Dictionary<string, (int Season, int Episode)> BuildPositionLookup(Dictionary<string, Guid> lastWatchedInfo, Dictionary<Guid, BaseItemEntity> lastWatchedEpisodes)
    {
        var positionLookup = new Dictionary<string, (int Season, int Episode)>();
        foreach (var kvp in lastWatchedInfo)
        {
            if (kvp.Value != Guid.Empty
                && lastWatchedEpisodes.TryGetValue(kvp.Value, out var lw)
                && lw.ParentIndexNumber.HasValue
                && lw.IndexNumber.HasValue)
            {
                positionLookup[kvp.Key] = (lw.ParentIndexNumber.Value, lw.IndexNumber.Value);
            }
        }

        return positionLookup;
    }

    private Dictionary<string, List<BaseItemEntity>> GetSpecialsBySeriesKey(NextUpScope scope, bool includeSpecials)
    {
        Dictionary<string, List<BaseItemEntity>> specialsBySeriesKey = new();
        if (includeSpecials)
        {
            var specialsQuery = scope.Context.BaseItems
                .AsNoTracking()
                .Where(e => e.Type == scope.EpisodeTypeName)
                .Where(e => e.SeriesPresentationUniqueKey != null && scope.SeriesKeys.Contains(e.SeriesPresentationUniqueKey))
                .Where(e => e.ParentIndexNumber == 0)
                .Where(e => !e.IsVirtualItem);
            specialsQuery = _queryHelpers.ApplyAccessFiltering(scope.Context, specialsQuery, scope.Filter);
            specialsQuery = _queryHelpers.ApplyNavigations(specialsQuery, scope.Filter).AsSingleQuery();

            foreach (var special in specialsQuery)
            {
                var key = special.SeriesPresentationUniqueKey!;
                if (!specialsBySeriesKey.TryGetValue(key, out var list))
                {
                    list = new List<BaseItemEntity>();
                    specialsBySeriesKey[key] = list;
                }

                list.Add(special);
            }
        }

        return specialsBySeriesKey;
    }
}
