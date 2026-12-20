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
    private Dictionary<Guid, BaseItemEntity> LoadLastWatchedEpisodes(NextUpQuery query, Dictionary<string, Guid> lastWatchedInfo, Dictionary<string, Guid> lastWatchedByDateInfo)
    {
        var allLastWatchedIds = lastWatchedInfo.Values
            .Concat(lastWatchedByDateInfo.Values)
            .Where(id => id != Guid.Empty)
            .Distinct()
            .ToList();
        var lwQuery = query.Context.BaseItems.AsNoTracking().Where(e => allLastWatchedIds.Contains(e.Id));
        lwQuery = _queryHelpers.ApplyNavigations(lwQuery, query.Filter);
        var lastWatchedEpisodes = lwQuery.ToDictionary(e => e.Id);

        return lastWatchedEpisodes;
    }

    private void FillSpecials(NextUpQuery query, Dictionary<string, List<BaseItemEntity>> specialsBySeriesKey)
    {
        var specialsQuery = query.Context.BaseItems
            .AsNoTracking()
            .Where(e => e.Type == query.EpisodeTypeName)
            .Where(e => e.SeriesPresentationUniqueKey != null && query.SeriesKeys.Contains(e.SeriesPresentationUniqueKey))
            .Where(e => e.ParentIndexNumber == 0)
            .Where(e => !e.IsVirtualItem);
        specialsQuery = _queryHelpers.ApplyAccessFiltering(query.Context, specialsQuery, query.Filter);
        specialsQuery = _queryHelpers.ApplyNavigations(specialsQuery, query.Filter).AsSingleQuery();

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

    private static Dictionary<string, (int Season, int Episode)> BuildPositionLookup(Dictionary<string, Guid> lastWatchedInfo, Dictionary<Guid, BaseItemEntity> lastWatchedEpisodes)
    {
        var positionLookup = new Dictionary<string, (int Season, int Episode)>();
        foreach (var kvp in lastWatchedInfo)
        {
            if (TryGetKnownEpisode(lastWatchedEpisodes, kvp.Value, out var lw)
                && HasSeasonAndEpisode(lw.ParentIndexNumber, lw.IndexNumber))
            {
                positionLookup[kvp.Key] = (lw.ParentIndexNumber.Value, lw.IndexNumber.Value);
            }
        }

        return positionLookup;
    }

    private static bool TryGetKnownEpisode(Dictionary<Guid, BaseItemEntity> lastWatchedEpisodes, Guid id, [NotNullWhen(true)] out BaseItemEntity? lw)
    {
        lw = default;
        return id != Guid.Empty
            && lastWatchedEpisodes.TryGetValue(id, out lw);
    }

    private static bool HasSeasonAndEpisode([NotNullWhen(true)] int? season, [NotNullWhen(true)] int? episode)
    {
        return season.HasValue
            && episode.HasValue;
    }

    private Dictionary<Guid, BaseItemEntity> LoadNextEpisodes(NextUpQuery query, HashSet<Guid> nextEpisodeIds)
    {
        var nextEpisodes = new Dictionary<Guid, BaseItemEntity>();
        if (nextEpisodeIds.Count > 0)
        {
            var nextQuery = query.Context.BaseItems.AsNoTracking().Where(e => nextEpisodeIds.Contains(e.Id));
            nextQuery = _queryHelpers.ApplyNavigations(nextQuery, query.Filter).AsSingleQuery();
            nextEpisodes = nextQuery.ToDictionary(e => e.Id);
        }

        return nextEpisodes;
    }
}
