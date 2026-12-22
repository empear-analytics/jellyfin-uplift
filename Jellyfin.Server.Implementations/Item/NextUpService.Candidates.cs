#pragma warning disable RS0030 // Do not use banned APIs

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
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
public partial class NextUpService
{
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
            if (!TryGetLastWatchedEpisode(lastWatchedByDateInfo, lastWatchedEpisodes, seriesKey, out var lastByDateEntity))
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

    private static bool TryGetLastWatchedEpisode(Dictionary<string, Guid> lastWatchedByDateInfo, Dictionary<Guid, BaseItemEntity> lastWatchedEpisodes, string seriesKey, [NotNullWhen(true)] out BaseItemEntity? lastByDateEntity)
    {
        lastByDateEntity = null;
        if (!lastWatchedByDateInfo.TryGetValue(seriesKey, out var lastByDateId))
        {
            return false;
        }

        lastByDateEntity = lastWatchedEpisodes.GetValueOrDefault(lastByDateId);
        if (lastByDateEntity is null)
        {
            return false;
        }

        return true;
    }
}
