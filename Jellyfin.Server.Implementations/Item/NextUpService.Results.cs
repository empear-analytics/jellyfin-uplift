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
public partial class NextUpService
{
    private NextUpEpisodeBatchResult BuildBatchResult(NextUpQuery query, NextUpLookups lookups, string seriesKey)
    {
        var batchResult = new NextUpEpisodeBatchResult();

        if (lookups.LastWatchedInfo.TryGetValue(seriesKey, out var lwId) && lwId != Guid.Empty)
        {
            if (lookups.LastWatchedEpisodes.TryGetValue(lwId, out var entity))
            {
                batchResult.LastWatched = _queryHelpers.DeserializeBaseItem(entity, query.Filter.SkipDeserialization);
            }
        }

        if (lookups.SeriesNextIdMap.TryGetValue(seriesKey, out var nextId) && lookups.NextEpisodes.TryGetValue(nextId, out var nextEntity))
        {
            batchResult.NextUp = _queryHelpers.DeserializeBaseItem(nextEntity, query.Filter.SkipDeserialization);
        }

        if (lookups.IncludeSpecials && lookups.SpecialsBySeriesKey.TryGetValue(seriesKey, out var specials))
        {
            batchResult.Specials = specials.Select(s => _queryHelpers.DeserializeBaseItem(s, query.Filter.SkipDeserialization)!).ToList();
        }
        else
        {
            batchResult.Specials = Array.Empty<BaseItemDto>();
        }

        ApplyRewatchingEntries(query, lookups, seriesKey, batchResult);

        return batchResult;
    }

    private void ApplyRewatchingEntries(NextUpQuery query, NextUpLookups lookups, string seriesKey, NextUpEpisodeBatchResult batchResult)
    {
        if (lookups.IncludeWatchedForRewatching)
        {
            if (lookups.LastWatchedByDateInfo.TryGetValue(seriesKey, out var lastByDateId) &&
                lookups.LastWatchedEpisodes.TryGetValue(lastByDateId, out var lastByDateEntity))
            {
                batchResult.LastWatchedForRewatching = _queryHelpers.DeserializeBaseItem(lastByDateEntity, query.Filter.SkipDeserialization);
            }

            if (lookups.SeriesNextPlayedIdMap.TryGetValue(seriesKey, out var nextPlayedId) &&
                lookups.NextEpisodes.TryGetValue(nextPlayedId, out var nextPlayedEntity))
            {
                batchResult.NextPlayedForRewatching = _queryHelpers.DeserializeBaseItem(nextPlayedEntity, query.Filter.SkipDeserialization);
            }
        }
    }

    private readonly record struct NextUpLookups(Dictionary<string, Guid> LastWatchedInfo, Dictionary<Guid, BaseItemEntity> LastWatchedEpisodes, Dictionary<string, Guid> SeriesNextIdMap, Dictionary<Guid, BaseItemEntity> NextEpisodes, Dictionary<string, List<BaseItemEntity>> SpecialsBySeriesKey, Dictionary<string, Guid> LastWatchedByDateInfo, Dictionary<string, Guid> SeriesNextPlayedIdMap, bool IncludeSpecials, bool IncludeWatchedForRewatching);
}
