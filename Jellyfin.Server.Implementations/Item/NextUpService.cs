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
public partial class NextUpService : INextUpService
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

        var scope = new NextUpScope(context, episodeTypeName, seriesKeys, userId, filter, includeSpecials, includeWatchedForRewatching);
        var lastWatchedInfo = GetLastWatchedInfo(scope);

        var lastWatchedByDateInfo = GetLastWatchedByDateInfo(scope, includeWatchedForRewatching);

        var lastWatchedEpisodes = GetLastWatchedEpisodes(scope, lastWatchedInfo, lastWatchedByDateInfo);

        var specialsBySeriesKey = GetSpecialsBySeriesKey(scope, includeSpecials);

        var positionLookup = BuildPositionLookup(lastWatchedInfo, lastWatchedEpisodes);

        var nextEpisodeIds = new HashSet<Guid>();
        var seriesNextIdMap = new Dictionary<string, Guid>();

        FindNextUnplayedEpisodes(scope, positionLookup, nextEpisodeIds, seriesNextIdMap);

        var seriesNextPlayedIdMap = FindNextPlayedEpisodes(scope, lastWatchedByDateInfo, lastWatchedEpisodes, nextEpisodeIds);

        var nextEpisodes = GetNextEpisodes(scope, nextEpisodeIds);

        var result = new Dictionary<string, NextUpEpisodeBatchResult>();
        var matches = new NextUpMatches(lastWatchedInfo, lastWatchedByDateInfo, lastWatchedEpisodes, seriesNextIdMap, seriesNextPlayedIdMap, nextEpisodes, specialsBySeriesKey);
        foreach (var seriesKey in seriesKeys)
        {
            var batchResult = BuildBatchResult(scope, matches, seriesKey);

            result[seriesKey] = batchResult;
        }

        return result;
    }

    private readonly record struct NextUpScope(JellyfinDbContext Context, string EpisodeTypeName, IReadOnlyList<string> SeriesKeys, Guid UserId, InternalItemsQuery Filter, bool IncludeSpecials, bool IncludeWatchedForRewatching);

    private readonly record struct NextUpMatches(Dictionary<string, Guid> LastWatchedInfo, Dictionary<string, Guid> LastWatchedByDateInfo, Dictionary<Guid, BaseItemEntity> LastWatchedEpisodes, Dictionary<string, Guid> SeriesNextIdMap, Dictionary<string, Guid> SeriesNextPlayedIdMap, Dictionary<Guid, BaseItemEntity> NextEpisodes, Dictionary<string, List<BaseItemEntity>> SpecialsBySeriesKey);
}
