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
    private void FillRewatchingResults(NextUpScope scope, NextUpMatches matches, string seriesKey, NextUpEpisodeBatchResult batchResult)
    {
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
    }
}
