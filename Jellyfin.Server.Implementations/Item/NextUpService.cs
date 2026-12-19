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

/// <summary>
/// Provides next-up episode query operations.
/// </summary>
public class NextUpService : INextUpService
{
    private readonly IDbContextFactory<JellyfinDbContext> _dbProvider;
    private readonly IItemTypeLookup _itemTypeLookup;
    private readonly IItemQueryHelpers _queryHelpers;

    /// <summary>
    /// Initializes a new instance of the <see cref="NextUpService"/> class.
    /// </summary>
    /// <param name="dbProvider">The database context factory.</param>
    /// <param name="itemTypeLookup">The item type lookup.</param>
    /// <param name="queryHelpers">The shared query helpers.</param>
    public NextUpService(
        IDbContextFactory<JellyfinDbContext> dbProvider,
        IItemTypeLookup itemTypeLookup,
        IItemQueryHelpers queryHelpers)
    {
        _dbProvider = dbProvider;
        _itemTypeLookup = itemTypeLookup;
        _queryHelpers = queryHelpers;
    }

    /// <inheritdoc />
    public IReadOnlyList<string> GetNextUpSeriesKeys(InternalItemsQuery filter, DateTime dateCutoff)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(filter.User);

        using var context = _dbProvider.CreateDbContext();

        var query = context.BaseItems
            .AsNoTracking()
            .Where(i => filter.TopParentIds.Contains(i.TopParentId!.Value))
            .Where(i => i.Type == _itemTypeLookup.BaseItemKindNames[BaseItemKind.Episode])
            .Join(
                context.UserData.AsNoTracking().Where(e => e.ItemId != EF.Constant(BaseItemRepository.PlaceholderId)),
                i => new { UserId = filter.User.Id, ItemId = i.Id },
                u => new { u.UserId, u.ItemId },
                (entity, data) => new { Item = entity, UserData = data })
            .GroupBy(g => g.Item.SeriesPresentationUniqueKey)
            .Select(g => new { g.Key, LastPlayedDate = g.Max(u => u.UserData.LastPlayedDate) })
            .Where(g => g.Key != null && g.LastPlayedDate != null && g.LastPlayedDate >= dateCutoff)
            .OrderByDescending(g => g.LastPlayedDate)
            .Select(g => g.Key!);

        if (filter.Limit.HasValue)
        {
            query = query.Take(filter.Limit.Value);
        }

        return query.ToArray();
    }

    /// <inheritdoc />
    public IReadOnlyDictionary<string, NextUpEpisodeBatchResult> GetNextUpEpisodesBatch(
        InternalItemsQuery filter,
        IReadOnlyList<string> seriesKeys,
        bool includeSpecials,
        bool includeWatchedForRewatching)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(filter.User);

        if (seriesKeys.Count == 0)
        {
            return new Dictionary<string, NextUpEpisodeBatchResult>();
        }

        _queryHelpers.PrepareFilterQuery(filter);
        using var context = _dbProvider.CreateDbContext();

        var userId = filter.User.Id;
        var episodeTypeName = _itemTypeLookup.BaseItemKindNames[BaseItemKind.Episode];
        var query = new NextUpQuery(context, filter, seriesKeys, episodeTypeName, userId);

        var lastWatchedBase = context.BaseItems
            .AsNoTracking()
            .Where(e => e.Type == episodeTypeName)
            .Where(e => e.SeriesPresentationUniqueKey != null && seriesKeys.Contains(e.SeriesPresentationUniqueKey))
            .Where(e => e.ParentIndexNumber != 0)
            .Where(DescendantQueryHelper.IsPlayedBy(userId));
        lastWatchedBase = _queryHelpers.ApplyAccessFiltering(context, lastWatchedBase, filter);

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

        Dictionary<string, Guid> lastWatchedByDateInfo = new();
        if (includeWatchedForRewatching)
        {
            lastWatchedByDateInfo = LoadLastWatchedByDateInfo(query);
        }

        var allLastWatchedIds = lastWatchedInfo.Values
            .Concat(lastWatchedByDateInfo.Values)
            .Where(id => id != Guid.Empty)
            .Distinct()
            .ToList();
        var lwQuery = context.BaseItems.AsNoTracking().Where(e => allLastWatchedIds.Contains(e.Id));
        lwQuery = _queryHelpers.ApplyNavigations(lwQuery, filter);
        var lastWatchedEpisodes = lwQuery.ToDictionary(e => e.Id);

        Dictionary<string, List<BaseItemEntity>> specialsBySeriesKey = new();
        if (includeSpecials)
        {
            var specialsQuery = context.BaseItems
                .AsNoTracking()
                .Where(e => e.Type == episodeTypeName)
                .Where(e => e.SeriesPresentationUniqueKey != null && seriesKeys.Contains(e.SeriesPresentationUniqueKey))
                .Where(e => e.ParentIndexNumber == 0)
                .Where(e => !e.IsVirtualItem);
            specialsQuery = _queryHelpers.ApplyAccessFiltering(context, specialsQuery, filter);
            specialsQuery = _queryHelpers.ApplyNavigations(specialsQuery, filter).AsSingleQuery();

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

        var nextEpisodeIds = new HashSet<Guid>();
        var seriesNextIdMap = new Dictionary<string, Guid>();

        CollectNextUnplayed(query, positionLookup, nextEpisodeIds, seriesNextIdMap);

        var seriesNextPlayedIdMap = new Dictionary<string, Guid>();
        if (includeWatchedForRewatching)
        {
            seriesNextPlayedIdMap = CollectNextPlayed(query, lastWatchedByDateInfo, lastWatchedEpisodes, nextEpisodeIds);
        }

        var nextEpisodes = new Dictionary<Guid, BaseItemEntity>();
        if (nextEpisodeIds.Count > 0)
        {
            var nextQuery = context.BaseItems.AsNoTracking().Where(e => nextEpisodeIds.Contains(e.Id));
            nextQuery = _queryHelpers.ApplyNavigations(nextQuery, filter).AsSingleQuery();
            nextEpisodes = nextQuery.ToDictionary(e => e.Id);
        }

        var result = new Dictionary<string, NextUpEpisodeBatchResult>();
        foreach (var seriesKey in seriesKeys)
        {
            var batchResult = new NextUpEpisodeBatchResult();

            if (lastWatchedInfo.TryGetValue(seriesKey, out var lwId) && lwId != Guid.Empty)
            {
                if (lastWatchedEpisodes.TryGetValue(lwId, out var entity))
                {
                    batchResult.LastWatched = _queryHelpers.DeserializeBaseItem(entity, filter.SkipDeserialization);
                }
            }

            if (seriesNextIdMap.TryGetValue(seriesKey, out var nextId) && nextEpisodes.TryGetValue(nextId, out var nextEntity))
            {
                batchResult.NextUp = _queryHelpers.DeserializeBaseItem(nextEntity, filter.SkipDeserialization);
            }

            if (includeSpecials && specialsBySeriesKey.TryGetValue(seriesKey, out var specials))
            {
                batchResult.Specials = specials.Select(s => _queryHelpers.DeserializeBaseItem(s, filter.SkipDeserialization)!).ToList();
            }
            else
            {
                batchResult.Specials = Array.Empty<BaseItemDto>();
            }

            if (includeWatchedForRewatching)
            {
                if (lastWatchedByDateInfo.TryGetValue(seriesKey, out var lastByDateId) &&
                    lastWatchedEpisodes.TryGetValue(lastByDateId, out var lastByDateEntity))
                {
                    batchResult.LastWatchedForRewatching = _queryHelpers.DeserializeBaseItem(lastByDateEntity, filter.SkipDeserialization);
                }

                if (seriesNextPlayedIdMap.TryGetValue(seriesKey, out var nextPlayedId) &&
                    nextEpisodes.TryGetValue(nextPlayedId, out var nextPlayedEntity))
                {
                    batchResult.NextPlayedForRewatching = _queryHelpers.DeserializeBaseItem(nextPlayedEntity, filter.SkipDeserialization);
                }
            }

            result[seriesKey] = batchResult;
        }

        return result;
    }

    private Dictionary<string, Guid> LoadLastWatchedByDateInfo(NextUpQuery query)
    {
        Dictionary<string, Guid> lastWatchedByDateInfo;
        var lastWatchedByDateBase = query.Context.BaseItems
            .AsNoTracking()
            .Where(e => e.Type == query.EpisodeTypeName)
            .Where(e => e.SeriesPresentationUniqueKey != null && query.SeriesKeys.Contains(e.SeriesPresentationUniqueKey))
            .Where(e => e.ParentIndexNumber != 0);
        lastWatchedByDateBase = _queryHelpers.ApplyAccessFiltering(query.Context, lastWatchedByDateBase, query.Filter);

        // Use an explicit Join (INNER JOIN) instead of SelectMany on a collection navigation.
        // SelectMany on UserData with a correlated Where would translate to APPLY,
        // which SQLite does not support.
        // Access filtering leaves only primaries in the base query, but a play can be recorded
        // against any version, so each row is attributed to its group's primary before the join.
        var playedByGroupPrimary = query.Context.UserData
            .AsNoTracking()
            .Where(ud => ud.ItemId != EF.Constant(BaseItemRepository.PlaceholderId))
            .Where(ud => ud.Played)
            .Join(
                query.Context.BaseItems.AsNoTracking(),
                ud => ud.ItemId,
                bi => bi.Id,
                (ud, bi) => new { ud.UserId, ItemId = bi.PrimaryVersionId ?? bi.Id, ud.LastPlayedDate });

        var playedWithDates = lastWatchedByDateBase
            .Join(
                playedByGroupPrimary,
                e => new { UserId = query.UserId, ItemId = e.Id },
                ud => new { ud.UserId, ud.ItemId },
                (e, ud) => new { EpisodeId = e.Id, e.SeriesPresentationUniqueKey, ud.LastPlayedDate })
            .ToList();

        lastWatchedByDateInfo = playedWithDates
            .OrderByDescending(x => x.LastPlayedDate)
            .DistinctBy(x => x.SeriesPresentationUniqueKey)
            .ToDictionary(x => x.SeriesPresentationUniqueKey!, x => x.EpisodeId);

        return lastWatchedByDateInfo;
    }

    private void CollectNextUnplayed(NextUpQuery query, Dictionary<string, (int Season, int Episode)> positionLookup, HashSet<Guid> nextEpisodeIds, Dictionary<string, Guid> seriesNextIdMap)
    {
        var allUnplayedBase = query.Context.BaseItems
            .AsNoTracking()
            .Where(e => e.Type == query.EpisodeTypeName)
            .Where(e => e.SeriesPresentationUniqueKey != null && query.SeriesKeys.Contains(e.SeriesPresentationUniqueKey))
            .Where(e => e.ParentIndexNumber != 0)
            .Where(e => !e.IsVirtualItem)
            .Where(DescendantQueryHelper.IsUnplayedBy(query.UserId));
        allUnplayedBase = _queryHelpers.ApplyAccessFiltering(query.Context, allUnplayedBase, query.Filter);
        var allUnplayedCandidates = allUnplayedBase
            .Select(e => new
            {
                e.Id,
                e.SeriesPresentationUniqueKey,
                e.ParentIndexNumber,
                EpisodeNumber = e.IndexNumber
            })
            .ToList();

        foreach (var seriesKey in query.SeriesKeys)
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

    private Dictionary<string, Guid> CollectNextPlayed(NextUpQuery query, Dictionary<string, Guid> lastWatchedByDateInfo, Dictionary<Guid, BaseItemEntity> lastWatchedEpisodes, HashSet<Guid> nextEpisodeIds)
    {
        var seriesNextPlayedIdMap = new Dictionary<string, Guid>();
        var allPlayedBase = query.Context.BaseItems
            .AsNoTracking()
            .Where(e => e.Type == query.EpisodeTypeName)
            .Where(e => e.SeriesPresentationUniqueKey != null && query.SeriesKeys.Contains(e.SeriesPresentationUniqueKey))
            .Where(e => e.ParentIndexNumber != 0)
            .Where(e => !e.IsVirtualItem)
            .Where(DescendantQueryHelper.IsPlayedBy(query.UserId));
        allPlayedBase = _queryHelpers.ApplyAccessFiltering(query.Context, allPlayedBase, query.Filter);
        var allPlayedCandidates = allPlayedBase
            .Select(e => new
            {
                e.Id,
                e.SeriesPresentationUniqueKey,
                e.ParentIndexNumber,
                EpisodeNumber = e.IndexNumber
            })
            .ToList();

        foreach (var seriesKey in query.SeriesKeys)
        {
            if (!lastWatchedByDateInfo.TryGetValue(seriesKey, out var lastByDateId))
            {
                continue;
            }

            var lastByDateEntity = lastWatchedEpisodes.GetValueOrDefault(lastByDateId);
            if (lastByDateEntity is null)
            {
                continue;
            }

            var playedCandidates = allPlayedCandidates
                .Where(c => c.SeriesPresentationUniqueKey == seriesKey);

            if (lastByDateEntity.ParentIndexNumber.HasValue && lastByDateEntity.IndexNumber.HasValue)
            {
                var lastSeason = lastByDateEntity.ParentIndexNumber.Value;
                var lastEp = lastByDateEntity.IndexNumber.Value;
                playedCandidates = playedCandidates.Where(c =>
                    c.ParentIndexNumber > lastSeason
                    || (c.ParentIndexNumber == lastSeason && c.EpisodeNumber > lastEp));
            }

            var nextPlayedCandidate = playedCandidates
                .OrderBy(c => c.ParentIndexNumber)
                .ThenBy(c => c.EpisodeNumber)
                .FirstOrDefault();

            if (nextPlayedCandidate is not null && nextPlayedCandidate.Id != Guid.Empty)
            {
                nextEpisodeIds.Add(nextPlayedCandidate.Id);
                seriesNextPlayedIdMap[seriesKey] = nextPlayedCandidate.Id;
            }
        }

        return seriesNextPlayedIdMap;
    }

    private readonly record struct NextUpQuery(JellyfinDbContext Context, InternalItemsQuery Filter, IReadOnlyList<string> SeriesKeys, string EpisodeTypeName, Guid UserId);
}
