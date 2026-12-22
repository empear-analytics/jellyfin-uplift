#pragma warning disable RS0030 // Do not use banned APIs

using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Extensions;
using MediaBrowser.Controller.Entities;
using Microsoft.EntityFrameworkCore;
using BaseItemDto = MediaBrowser.Controller.Entities.BaseItem;

namespace Jellyfin.Server.Implementations.Item;

public sealed partial class BaseItemRepository
{
    /// <summary>
    /// Gets the latest TV show items with smart Season/Series container selection.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This method implements intelligent container selection for TV shows in the "Latest" section.
    /// Instead of always showing individual episodes, it analyzes recent additions and may return
    /// a Season or Series container when multiple related episodes were recently added.
    /// </para>
    /// <para>
    /// The selection logic is:
    /// <list type="bullet">
    ///     <item>If recent episodes span multiple seasons → return the Series</item>
    ///     <item>If multiple recent episodes are from one season AND the series has multiple seasons → return the Season</item>
    ///     <item>If multiple recent episodes are from one season AND the series has only one season → return the Series</item>
    ///     <item>Otherwise → return the most recent Episode</item>
    /// </list>
    /// </para>
    /// </remarks>
    /// <param name="context">The database context.</param>
    /// <param name="baseQuery">The base query with filters already applied.</param>
    /// <param name="filter">The query filter options.</param>
    /// <param name="limit">Maximum number of items to return.</param>
    /// <returns>A list of BaseItemDto representing the latest TV content.</returns>
    private IReadOnlyList<BaseItemDto> GetLatestTvShowItems(JellyfinDbContext context, IQueryable<BaseItemEntity> baseQuery, InternalItemsQuery filter, int? limit)
    {
        // Episodes added within this window are considered "recently added together"
        const double RecentAdditionWindowHours = 24.0;

        var (topSeriesNames, globalCutoff) = LoadTopSeries(baseQuery, limit, RecentAdditionWindowHours);

        // Restrict to episodes of the top series, optionally bounded by the global cutoff.
        var episodeQuery = RestrictToTopSeries(baseQuery, topSeriesNames, globalCutoff);

        // Lightweight projection: only the columns needed for the in-memory analysis below.
        var allEpisodes = episodeQuery
            .OrderByDescending(e => e.DateCreated)
            .ThenByDescending(e => e.Id)
            .Select(e => new { e.Id, e.SeriesName, e.DateCreated, e.SeasonId, e.SeriesId })
            .AsEnumerable();

        // Collect all season/series IDs we'll need to look up for count information
        var allSeasonIds = new HashSet<Guid>();
        var allSeriesIds = new HashSet<Guid>();

        // Analysis data for each series: recent episode count, season IDs, and the most recent episode ID
        var analysisData = new List<(
            int RecentEpisodeCount,
            List<Guid> SeasonIds,
            Guid? FirstRecentSeriesId,
            DateTime MaxDate,
            Guid MostRecentEpisodeId)>();

        // Step 3: Analyze each series to identify recent additions within the time window
        foreach (var group in allEpisodes.GroupBy(e => e.SeriesName))
        {
            var episodes = group.ToList();
            var mostRecentDate = episodes[0].DateCreated ?? DateTime.MinValue;
            var recentCutoff = mostRecentDate.AddHours(-RecentAdditionWindowHours);

            // Find episodes added within the recent window
            var recentEpisodeCount = 0;
            var seasonIdSet = new HashSet<Guid>();
            Guid? firstRecentSeriesId = null;

            foreach (var ep in episodes)
            {
                if (!(ep.DateCreated >= recentCutoff))
                {
                    continue;
                }

                recentEpisodeCount++;
                if (ep.SeasonId.HasValue)
                {
                    seasonIdSet.Add(ep.SeasonId.Value);
                }

                firstRecentSeriesId ??= ep.SeriesId;
            }

            var seasonIds = seasonIdSet.ToList();
            analysisData.Add((recentEpisodeCount, seasonIds, firstRecentSeriesId, mostRecentDate, episodes[0].Id));

            // Track all unique season/series IDs for batch lookups
            TrackLookupIds(seasonIds, firstRecentSeriesId, allSeasonIds, allSeriesIds);
        }

        // Step 4: Batch fetch counts - episodes per season and seasons per series
        // These counts help determine whether to show Season or Series as the container
        var episodeType = _itemTypeLookup.BaseItemKindNames[BaseItemKind.Episode];
        var seasonType = _itemTypeLookup.BaseItemKindNames[BaseItemKind.Season];
        var seasonEpisodeCounts = GetSeasonEpisodeCounts(context, allSeasonIds, episodeType);

        var seriesSeasonCounts = GetSeriesSeasonCounts(context, allSeriesIds, seasonType);

        // Step 5: Apply the container selection logic for each series.
        // For each series, decide which entity best represents the recent additions:
        //   - 1 episode added → show the Episode itself
        //   - Multiple episodes in 1 season (multi-season series) → show the Season
        //   - Multiple episodes in 1 season (single-season series) → show the Series
        //   - Episodes across multiple seasons → show the Series
        var entitiesToFetch = new HashSet<Guid>();
        var seriesResults = BuildSeriesResults(analysisData, seasonEpisodeCounts, seriesSeasonCounts, entitiesToFetch);

        // Step 5b: A container is what gets returned, so it has to pass the user's access
        // filters on its own - a matching episode does not make a Season or Series the user
        // may not see visible. Containers that don't pass are replaced by their episode.
        RestrictContainers(context, filter, seriesResults, entitiesToFetch);

        // Step 6: Fetch the Season/Series entities we decided to return
        var entities = FetchEntities(context, entitiesToFetch, filter);

        // Step 7: Build final results, preferring Season > Series > Episode.
        // All needed entities are already fetched in step 6 with navigation properties.
        var results = SelectResultEntities(seriesResults, entities);
        return OrderAndDeserialize(results, filter, limit);
    }

    private static List<(BaseItemEntity Entity, DateTime MaxDate)> SelectResultEntities(
        List<(Guid? SeasonId, Guid? SeriesId, DateTime MaxDate, Guid MostRecentEpisodeId)> seriesResults,
        Dictionary<Guid, BaseItemEntity> entities)
    {
        var results = new List<(BaseItemEntity Entity, DateTime MaxDate)>(seriesResults.Count);
        foreach (var seriesResult in seriesResults)
        {
            if (TryPickEntity(seriesResult, entities, out var entity))
            {
                results.Add((entity, seriesResult.MaxDate));
            }
        }

        return results;
    }

    private static (List<string> TopSeriesNames, DateTime? GlobalCutoff) LoadTopSeries(IQueryable<BaseItemEntity> baseQuery, int? limit, double recentAdditionWindowHours)
    {
        // Step 1: Find the top N series with recently added content, ordered by most recent addition
        var topSeriesWithDates = baseQuery
            .Where(e => e.SeriesName != null)
            .GroupBy(e => e.SeriesName)
            .Select(g => new { SeriesName = g.Key!, MaxDate = g.Max(e => e.DateCreated) })
            .OrderByDescending(g => g.MaxDate);

        if (limit.HasValue)
        {
            topSeriesWithDates = topSeriesWithDates.Take(limit.Value).OrderByDescending(g => g.MaxDate);
        }

        // Materialize series names and cutoff to avoid embedding the GroupBy+OrderBy
        // expression tree as a subquery inside the episode query.
        var topSeriesData = topSeriesWithDates
            .Select(g => new { g.SeriesName, g.MaxDate })
            .ToList();
        var topSeriesNames = topSeriesData.Select(g => g.SeriesName).ToList();

        // Compute a global date cutoff: the oldest series' max date minus the window.
        // Episodes before this cutoff cannot be in any series' "recent additions" window,
        // so we can safely exclude them to avoid loading ancient episodes.
        var globalCutoff = topSeriesData.Count > 0
            ? topSeriesData.Min(g => g.MaxDate)?.AddHours(-recentAdditionWindowHours)
            : null;

        return (topSeriesNames, globalCutoff);
    }

    private Dictionary<Guid, BaseItemEntity> FetchEntities(JellyfinDbContext context, HashSet<Guid> entitiesToFetch, InternalItemsQuery filter)
    {
        return entitiesToFetch.Count > 0
            ? ApplyNavigations(
                    context.BaseItems.AsNoTracking().Where(e => entitiesToFetch.Contains(e.Id)),
                    filter)
                .AsSingleQuery()
                .ToDictionary(e => e.Id)
            : [];
    }

    private static IQueryable<BaseItemEntity> RestrictToTopSeries(IQueryable<BaseItemEntity> baseQuery, List<string> topSeriesNames, DateTime? globalCutoff)
    {
        var episodeQuery = baseQuery.Where(e => e.SeriesName != null && topSeriesNames.Contains(e.SeriesName));
        if (globalCutoff is not null)
        {
            episodeQuery = episodeQuery.Where(e => e.DateCreated >= globalCutoff);
        }

        return episodeQuery;
    }

    private static void TrackLookupIds(List<Guid> seasonIds, Guid? firstRecentSeriesId, HashSet<Guid> allSeasonIds, HashSet<Guid> allSeriesIds)
    {
        foreach (var sid in seasonIds)
        {
            allSeasonIds.Add(sid);
        }

        if (firstRecentSeriesId.HasValue)
        {
            allSeriesIds.Add(firstRecentSeriesId.Value);
        }
    }

    private static bool TryPickEntity(
        (Guid? SeasonId, Guid? SeriesId, DateTime MaxDate, Guid MostRecentEpisodeId) seriesResult,
        Dictionary<Guid, BaseItemEntity> entities,
        out BaseItemEntity entity)
    {
        var (seasonId, seriesId, _, mostRecentEpisodeId) = seriesResult;
        if (seasonId.HasValue && entities.TryGetValue(seasonId.Value, out var seasonEntity))
        {
            entity = seasonEntity;
            return true;
        }

        if (seriesId.HasValue && entities.TryGetValue(seriesId.Value, out var seriesEntity))
        {
            entity = seriesEntity;
            return true;
        }

        if (entities.TryGetValue(mostRecentEpisodeId, out var episodeEntity))
        {
            entity = episodeEntity;
            return true;
        }

        entity = null!;
        return false;
    }

    private void RestrictContainers(
        JellyfinDbContext context,
        InternalItemsQuery filter,
        List<(Guid? SeasonId, Guid? SeriesId, DateTime MaxDate, Guid MostRecentEpisodeId)> seriesResults,
        HashSet<Guid> entitiesToFetch)
    {
        if (RequiresParentalRestrictions(filter) && entitiesToFetch.Count > 0)
        {
            var allowedContainerIds = ApplyParentalRestrictions(
                    context,
                    context.BaseItems.AsNoTracking().Where(e => entitiesToFetch.Contains(e.Id)),
                    filter)
                .Select(e => e.Id)
                .ToHashSet();

            for (var i = 0; i < seriesResults.Count; i++)
            {
                seriesResults[i] = RestrictContainer(seriesResults[i], allowedContainerIds, entitiesToFetch);
            }
        }
    }

    private static (Guid? SeasonId, Guid? SeriesId, DateTime MaxDate, Guid MostRecentEpisodeId) RestrictContainer(
        (Guid? SeasonId, Guid? SeriesId, DateTime MaxDate, Guid MostRecentEpisodeId) seriesResult,
        HashSet<Guid> allowedContainerIds,
        HashSet<Guid> entitiesToFetch)
    {
        var (seasonId, seriesId, maxDate, mostRecentEpisodeId) = seriesResult;
        if (seasonId.HasValue && !allowedContainerIds.Contains(seasonId.Value))
        {
            seasonId = null;
        }

        if (seriesId.HasValue && !allowedContainerIds.Contains(seriesId.Value))
        {
            seriesId = null;
        }

        if (seasonId is null && seriesId is null)
        {
            entitiesToFetch.Add(mostRecentEpisodeId);
        }

        return (seasonId, seriesId, maxDate, mostRecentEpisodeId);
    }

    private IReadOnlyList<BaseItemDto> OrderAndDeserialize(List<(BaseItemEntity Entity, DateTime MaxDate)> results, InternalItemsQuery filter, int? limit)
    {
        var finalResults = results
            .OrderByDescending(r => r.MaxDate)
            .ThenByDescending(r => r.Entity.Id);

        if (limit.HasValue)
        {
            finalResults = finalResults
            .Take(limit.Value)
            .OrderByDescending(r => r.MaxDate)
            .ThenByDescending(r => r.Entity.Id);
        }

        return finalResults
            .Select(r => DeserializeBaseItem(r.Entity, filter.SkipDeserialization))
            .Where(dto => dto is not null)
            .ToArray()!;
    }

    private static List<(Guid? SeasonId, Guid? SeriesId, DateTime MaxDate, Guid MostRecentEpisodeId)> BuildSeriesResults(List<(int RecentEpisodeCount, List<Guid> SeasonIds, Guid? FirstRecentSeriesId, DateTime MaxDate, Guid MostRecentEpisodeId)> analysisData, Dictionary<Guid, int> seasonEpisodeCounts, Dictionary<Guid, int> seriesSeasonCounts, HashSet<Guid> entitiesToFetch)
    {
        var seriesResults = new List<(Guid? SeasonId, Guid? SeriesId, DateTime MaxDate, Guid MostRecentEpisodeId)>(analysisData.Count);

        foreach (var (recentEpisodeCount, seasonIds, firstRecentSeriesId, maxDate, mostRecentEpisodeId) in analysisData)
        {
            Guid? seasonId = null;
            Guid? seriesId = null;

            if (seasonIds.Count == 1)
            {
                // All recent episodes are from a single season
                var sid = seasonIds[0];
                var totalEpisodes = seasonEpisodeCounts.GetValueOrDefault(sid, 0);
                var totalSeasonsInSeries = firstRecentSeriesId.HasValue
                    ? seriesSeasonCounts.GetValueOrDefault(firstRecentSeriesId.Value, 1)
                    : 1;

                // Check if multiple episodes were added, or if all episodes in the season were added
                var hasMultipleOrAllEpisodes = recentEpisodeCount > 1 || recentEpisodeCount == totalEpisodes;

                if (totalSeasonsInSeries > 1 && hasMultipleOrAllEpisodes)
                {
                    // Multi-season series with bulk additions: show the Season
                    seasonId = sid;
                    entitiesToFetch.Add(sid);
                }
                else if (hasMultipleOrAllEpisodes && firstRecentSeriesId.HasValue)
                {
                    // Single-season series with bulk additions: show the Series
                    seriesId = firstRecentSeriesId;
                    entitiesToFetch.Add(firstRecentSeriesId.Value);
                }

                // Otherwise: single episode, will fall through to show the Episode
            }
            else if (seasonIds.Count > 1 && firstRecentSeriesId.HasValue)
            {
                // Recent episodes span multiple seasons: show the Series
                seriesId = firstRecentSeriesId;
                entitiesToFetch.Add(seriesId!.Value);
            }

            if (seasonId is null && seriesId is null)
            {
                entitiesToFetch.Add(mostRecentEpisodeId);
            }

            seriesResults.Add((seasonId, seriesId, maxDate, mostRecentEpisodeId));
        }

        return seriesResults;
    }

    private static Dictionary<Guid, int> GetSeriesSeasonCounts(JellyfinDbContext context, HashSet<Guid> allSeriesIds, string seasonType)
    {
        var seriesSeasonCounts = allSeriesIds.Count > 0
            ? context.BaseItems
                .AsNoTracking()
                .Where(e => e.SeriesId.HasValue && allSeriesIds.Contains(e.SeriesId.Value) && e.Type == seasonType)
                .GroupBy(e => e.SeriesId!.Value)
                .Select(g => new { SeriesId = g.Key, Count = g.Count() })
                .ToDictionary(x => x.SeriesId, x => x.Count)
            : [];

        return seriesSeasonCounts;
    }

    private static Dictionary<Guid, int> GetSeasonEpisodeCounts(JellyfinDbContext context, HashSet<Guid> allSeasonIds, string episodeType)
    {
        var seasonEpisodeCounts = allSeasonIds.Count > 0
            ? context.BaseItems
                .AsNoTracking()
                .Where(e => e.SeasonId.HasValue && allSeasonIds.Contains(e.SeasonId.Value) && e.Type == episodeType)
                .GroupBy(e => e.SeasonId!.Value)
                .Select(g => new { SeasonId = g.Key, Count = g.Count() })
                .ToDictionary(x => x.SeasonId, x => x.Count)
            : [];

        return seasonEpisodeCounts;
    }
}
