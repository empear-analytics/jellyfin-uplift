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

    private Dictionary<Guid, BaseItemEntity> GetLastWatchedEpisodes(NextUpScope scope, Dictionary<string, Guid> lastWatchedInfo, Dictionary<string, Guid> lastWatchedByDateInfo)
    {
        var allLastWatchedIds = lastWatchedInfo.Values
            .Concat(lastWatchedByDateInfo.Values)
            .Where(id => id != Guid.Empty)
            .Distinct()
            .ToList();
        var lwQuery = scope.Context.BaseItems.AsNoTracking().Where(e => allLastWatchedIds.Contains(e.Id));
        lwQuery = _queryHelpers.ApplyNavigations(lwQuery, scope.Filter);
        var lastWatchedEpisodes = lwQuery.ToDictionary(e => e.Id);

        return lastWatchedEpisodes;
    }

    private Dictionary<string, Guid> GetLastWatchedByDateInfo(NextUpScope scope, bool includeWatchedForRewatching)
    {
        Dictionary<string, Guid> lastWatchedByDateInfo = new();
        if (includeWatchedForRewatching)
        {
            var lastWatchedByDateBase = scope.Context.BaseItems
                .AsNoTracking()
                .Where(e => e.Type == scope.EpisodeTypeName)
                .Where(e => e.SeriesPresentationUniqueKey != null && scope.SeriesKeys.Contains(e.SeriesPresentationUniqueKey))
                .Where(e => e.ParentIndexNumber != 0);
            lastWatchedByDateBase = _queryHelpers.ApplyAccessFiltering(scope.Context, lastWatchedByDateBase, scope.Filter);

            // Use an explicit Join (INNER JOIN) instead of SelectMany on a collection navigation.
            // SelectMany on UserData with a correlated Where would translate to APPLY,
            // which SQLite does not support.
            // Access filtering leaves only primaries in the base query, but a play can be recorded
            // against any version, so each row is attributed to its group's primary before the join.
            var playedByGroupPrimary = scope.Context.UserData
                .AsNoTracking()
                .Where(ud => ud.ItemId != EF.Constant(BaseItemRepository.PlaceholderId))
                .Where(ud => ud.Played)
                .Join(
                    scope.Context.BaseItems.AsNoTracking(),
                    ud => ud.ItemId,
                    bi => bi.Id,
                    (ud, bi) => new { ud.UserId, ItemId = bi.PrimaryVersionId ?? bi.Id, ud.LastPlayedDate });

            var playedWithDates = lastWatchedByDateBase
                .Join(
                    playedByGroupPrimary,
                    e => new { UserId = scope.UserId, ItemId = e.Id },
                    ud => new { ud.UserId, ud.ItemId },
                    (e, ud) => new { EpisodeId = e.Id, e.SeriesPresentationUniqueKey, ud.LastPlayedDate })
                .ToList();

            lastWatchedByDateInfo = playedWithDates
                .OrderByDescending(x => x.LastPlayedDate)
                .DistinctBy(x => x.SeriesPresentationUniqueKey)
                .ToDictionary(x => x.SeriesPresentationUniqueKey!, x => x.EpisodeId);
        }

        return lastWatchedByDateInfo;
    }

    private void FindNextUnplayedEpisodes(NextUpScope scope, Dictionary<string, (int Season, int Episode)> positionLookup, HashSet<Guid> nextEpisodeIds, Dictionary<string, Guid> seriesNextIdMap)
    {
        var allUnplayedBase = scope.Context.BaseItems
            .AsNoTracking()
            .Where(e => e.Type == scope.EpisodeTypeName)
            .Where(e => e.SeriesPresentationUniqueKey != null && scope.SeriesKeys.Contains(e.SeriesPresentationUniqueKey))
            .Where(e => e.ParentIndexNumber != 0)
            .Where(e => !e.IsVirtualItem)
            .Where(DescendantQueryHelper.IsUnplayedBy(scope.UserId));
        allUnplayedBase = _queryHelpers.ApplyAccessFiltering(scope.Context, allUnplayedBase, scope.Filter);
        var allUnplayedCandidates = allUnplayedBase
            .Select(e => new
            {
                e.Id,
                e.SeriesPresentationUniqueKey,
                e.ParentIndexNumber,
                EpisodeNumber = e.IndexNumber
            })
            .ToList();

        foreach (var seriesKey in scope.SeriesKeys)
        {
            var candidates = allUnplayedCandidates
                .Where(c => c.SeriesPresentationUniqueKey == seriesKey);

            if (positionLookup.TryGetValue(seriesKey, out var pos))
            {
                candidates = candidates.Where(c =>
                    c.ParentIndexNumber > pos.Season
                    || (c.ParentIndexNumber == pos.Season && c.EpisodeNumber > pos.Episode));
            }

            var nextCandidate = candidates
                .OrderBy(c => c.ParentIndexNumber)
                .ThenBy(c => c.EpisodeNumber)
                .FirstOrDefault();

            if (nextCandidate is not null && nextCandidate.Id != Guid.Empty)
            {
                nextEpisodeIds.Add(nextCandidate.Id);
                seriesNextIdMap[seriesKey] = nextCandidate.Id;
            }
        }
    }
}
