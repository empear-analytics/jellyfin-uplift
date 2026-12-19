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
    private NextUpEpisodeBatchResult BuildBatchResult(NextUpScope scope, NextUpMatches matches, string seriesKey)
    {
        var batchResult = new NextUpEpisodeBatchResult();

        if (matches.LastWatchedInfo.TryGetValue(seriesKey, out var lwId) && lwId != Guid.Empty)
        {
            if (matches.LastWatchedEpisodes.TryGetValue(lwId, out var entity))
            {
                batchResult.LastWatched = _queryHelpers.DeserializeBaseItem(entity, scope.Filter.SkipDeserialization);
            }
        }

        if (matches.SeriesNextIdMap.TryGetValue(seriesKey, out var nextId) && matches.NextEpisodes.TryGetValue(nextId, out var nextEntity))
        {
            batchResult.NextUp = _queryHelpers.DeserializeBaseItem(nextEntity, scope.Filter.SkipDeserialization);
        }

        if (scope.IncludeSpecials && matches.SpecialsBySeriesKey.TryGetValue(seriesKey, out var specials))
        {
            batchResult.Specials = specials.Select(s => _queryHelpers.DeserializeBaseItem(s, scope.Filter.SkipDeserialization)!).ToList();
        }
        else
        {
            batchResult.Specials = Array.Empty<BaseItemDto>();
        }

        if (scope.IncludeWatchedForRewatching)
        {
            if (matches.LastWatchedByDateInfo.TryGetValue(seriesKey, out var lastByDateId) &&
                matches.LastWatchedEpisodes.TryGetValue(lastByDateId, out var lastByDateEntity))
            {
                batchResult.LastWatchedForRewatching = _queryHelpers.DeserializeBaseItem(lastByDateEntity, scope.Filter.SkipDeserialization);
            }

            if (matches.SeriesNextPlayedIdMap.TryGetValue(seriesKey, out var nextPlayedId) &&
                matches.NextEpisodes.TryGetValue(nextPlayedId, out var nextPlayedEntity))
            {
                batchResult.NextPlayedForRewatching = _queryHelpers.DeserializeBaseItem(nextPlayedEntity, scope.Filter.SkipDeserialization);
            }
        }

        return batchResult;
    }
}
