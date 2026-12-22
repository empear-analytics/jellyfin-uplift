#pragma warning disable RS0030 // Do not use banned APIs

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Extensions;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Querying;
using Microsoft.EntityFrameworkCore;
using BaseItemDto = MediaBrowser.Controller.Entities.BaseItem;

namespace Jellyfin.Server.Implementations.Item;

public sealed partial class BaseItemRepository
{
    /// <inheritdoc />
    public IReadOnlyList<Guid> GetItemIdsList(InternalItemsQuery filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        PrepareFilterQuery(filter);

        using var context = _dbProvider.CreateDbContext();
        return ApplyQueryFilter(context.BaseItems.AsNoTracking().Where(e => e.Id != EF.Constant(PlaceholderId)), context, filter).Select(e => e.Id).ToArray();
    }

    /// <inheritdoc />
    public QueryResult<BaseItemDto> GetItems(InternalItemsQuery filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        if (SkipsTotalRecordCount(filter))
        {
            var returnList = GetItemList(filter);
            return new QueryResult<BaseItemDto>(
                filter.StartIndex,
                returnList.Count,
                returnList);
        }

        PrepareFilterQuery(filter);
        var result = new QueryResult<BaseItemDto>();

        using var context = _dbProvider.CreateDbContext();

        IQueryable<BaseItemEntity> dbQuery = PrepareItemQuery(context, filter);

        dbQuery = TranslateQuery(dbQuery, context, filter);
        dbQuery = ApplyGroupingFilter(context, dbQuery, filter);
        dbQuery = ApplyAdjacencyFilter(context, dbQuery, filter);

        if (filter.EnableTotalRecordCount)
        {
            result.TotalRecordCount = dbQuery.Count();
        }

        dbQuery = ApplyQueryPaging(dbQuery, filter);
        dbQuery = ApplyNavigations(dbQuery, filter);

        result.Items = dbQuery.AsEnumerable().Where(e => e != null).Select(w => DeserializeBaseItem(w, filter.SkipDeserialization)).Where(dto => dto != null).ToArray()!;
        result.StartIndex = filter.StartIndex ?? 0;
        return result;
    }

    private static bool SkipsTotalRecordCount(InternalItemsQuery filter)
    {
        return !filter.EnableTotalRecordCount || (!filter.Limit.HasValue && (filter.StartIndex ?? 0) == 0);
    }

    /// <inheritdoc />
    public IReadOnlyList<BaseItemDto> GetItemList(InternalItemsQuery filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        PrepareFilterQuery(filter);

        using var context = _dbProvider.CreateDbContext();
        IQueryable<BaseItemEntity> dbQuery = PrepareItemQuery(context, filter);

        dbQuery = TranslateQuery(dbQuery, context, filter);

        dbQuery = ApplyGroupingFilter(context, dbQuery, filter);
        dbQuery = ApplyAdjacencyFilter(context, dbQuery, filter);
        dbQuery = ApplyQueryPaging(dbQuery, filter);

        var hasRandomSort = filter.OrderBy.Any(e => e.OrderBy == ItemSortBy.Random);
        if (hasRandomSort)
        {
            var orderedIds = dbQuery.AsNoTracking().Select(e => e.Id).ToList();
            if (orderedIds.Count == 0)
            {
                return Array.Empty<BaseItemDto>();
            }

            var itemsById = ApplyNavigations(context.BaseItems.AsNoTracking().WhereOneOrMany(orderedIds, e => e.Id), filter)
                .AsSplitQuery()
                .AsEnumerable()
                .Select(w => DeserializeBaseItem(w, filter.SkipDeserialization))
                .Where(dto => dto != null)
                .ToDictionary(i => i!.Id);

            return orderedIds.Where(itemsById.ContainsKey).Select(id => itemsById[id]).ToArray()!;
        }

        dbQuery = ApplyNavigations(dbQuery, filter);

        return dbQuery.AsEnumerable().Where(e => e != null).Select(w => DeserializeBaseItem(w, filter.SkipDeserialization)).Where(dto => dto != null).ToArray()!;
    }

    /// <inheritdoc/>
    public IReadOnlyList<BaseItemDto> GetLatestItemList(InternalItemsQuery filter, CollectionType collectionType)
    {
        ArgumentNullException.ThrowIfNull(filter);
        PrepareFilterQuery(filter);

        // Early exit if collection type is not supported
        if (collectionType is not CollectionType.movies and not CollectionType.tvshows and not CollectionType.music and not CollectionType.unknown)
        {
            return [];
        }

        var limit = filter.Limit;
        using var context = _dbProvider.CreateDbContext();

        var baseQuery = PrepareItemQuery(context, filter);
        baseQuery = TranslateQuery(baseQuery, context, filter);

        if (collectionType is CollectionType.tvshows)
        {
            return GetLatestTvShowItems(context, baseQuery, filter, limit);
        }

        if (collectionType is CollectionType.movies)
        {
            return GetLatestMovieItems(context, baseQuery, filter, limit);
        }

        if (collectionType is CollectionType.unknown)
        {
            var moviesQuery = baseQuery.Where(e => e.SeriesName == null);
            var latestMovies = GetLatestMovieItems(context, moviesQuery, filter, limit);
            var latestShows = GetLatestTvShowItems(context, baseQuery, filter, limit);

            return latestMovies.Concat(latestShows)
                .OrderByDescending(dto => dto.DateCreated)
                .ThenByDescending(dto => dto.Id)
                .Take(limit ?? int.MaxValue)
                .ToList();
        }

        return GetLatestMusicAlbums(context, baseQuery, filter, limit);
    }

    private IReadOnlyList<BaseItemDto> GetLatestMusicAlbums(
        JellyfinDbContext context,
        IQueryable<BaseItemEntity> baseQuery,
        InternalItemsQuery filter,
        int? limit)
    {
        var musicAlbumTypeName = _itemTypeLookup.BaseItemKindNames[BaseItemKind.MusicAlbum]!;
        IQueryable<BaseItemEntity> topAlbumsQuery;

        // When the query is scoped to whole libraries, read the newest albums directly by their own TopParentId.
        if (filter.TopParentIds.Length > 0)
        {
            topAlbumsQuery = context.BaseItems.AsNoTracking()
                .Where(album => album.Type == musicAlbumTypeName
                    && !album.IsVirtualItem
                    && album.TopParentId.HasValue)
                .WhereOneOrMany(filter.TopParentIds, album => album.TopParentId!.Value);
        }
        else
        {
            // Fallback (e.g. AncestorIds-scoped callers): albums that are the parent of a matching track.
            var albumIdsWithMatchingTrack = context.AncestorIds
                .Join(baseQuery, ai => ai.ItemId, t => t.Id, (ai, _) => ai.ParentItemId);
            topAlbumsQuery = context.BaseItems.AsNoTracking()
                .Where(album => album.Type == musicAlbumTypeName)
                .Where(album => albumIdsWithMatchingTrack.Contains(album.Id));
        }

        // The album is what gets returned, and neither branch above reads it through the
        // user's filters, so its own parental restrictions have to be applied here: a
        // matching track does not make an album the user may not see visible.
        var orderedAlbums = ApplyParentalRestrictions(context, topAlbumsQuery, filter)
            .OrderByDescending(album => album.DateCreated)
            .ThenByDescending(album => album.Id);

        var albumIdsQuery = limit.HasValue
            ? orderedAlbums.Take(limit.Value).Select(a => a.Id)
            : orderedAlbums.Select(a => a.Id);

        return LoadLatestByIds(context, albumIdsQuery, filter);
    }

    // Keeping idsQuery deferred lets EF emit `WHERE Id IN (<subquery>)`.
    private IReadOnlyList<BaseItemDto> LoadLatestByIds(
        JellyfinDbContext context,
        IQueryable<Guid> idsQuery,
        InternalItemsQuery filter)
    {
        return LoadLatestOrdered(context.BaseItems.AsNoTracking().Where(e => idsQuery.Contains(e.Id)), filter);
    }

    private IReadOnlyList<BaseItemDto> LoadLatestByIds(
        JellyfinDbContext context,
        List<Guid> ids,
        InternalItemsQuery filter)
    {
        if (ids.Count == 0)
        {
            return [];
        }

        return LoadLatestOrdered(context.BaseItems.AsNoTracking().WhereOneOrMany(ids, e => e.Id), filter);
    }

    private IReadOnlyList<BaseItemDto> LoadLatestOrdered(IQueryable<BaseItemEntity> source, InternalItemsQuery filter)
    {
        var itemsQuery = ApplyNavigations(source, filter);

        return itemsQuery
            .OrderByDescending(e => e.DateCreated)
            .ThenByDescending(e => e.Id)
            .AsEnumerable()
            .Select(w => DeserializeBaseItem(w, filter.SkipDeserialization))
            .Where(dto => dto != null)
            .ToArray()!;
    }

    /// <summary>
    /// Gets the latest movies, deduplicated so each movie only appears once.
    /// </summary>
    /// <param name="context">The database context.</param>
    /// <param name="baseQuery">The query to pull movies from, with filters already applied.</param>
    /// <param name="filter">The original query filter, used when loading the final items.</param>
    /// <param name="limit">How many items to return.</param>
    /// <returns>The latest movies, newest first.</returns>
    private IReadOnlyList<BaseItemDto> GetLatestMovieItems(
        JellyfinDbContext context,
        IQueryable<BaseItemEntity> baseQuery,
        InternalItemsQuery filter,
        int? limit)
    {
        // Pick, per PresentationUniqueKey, the newest item; return the newest `limit` of those.
        // Build up until limit by streaming through results and deduplicating on the fly.
        var orderedIds = baseQuery
            .Where(e => e.PresentationUniqueKey != null)
            .OrderByDescending(e => e.DateCreated)
            .ThenByDescending(e => e.Id)
            .Select(e => new { e.Id, e.PresentationUniqueKey });

        // DistinctBy and Take are lazy, so enumeration stops as soon as limit distinct keys are read.
        var firstIds = orderedIds
            .AsEnumerable()
            .DistinctBy(row => row.PresentationUniqueKey)
            .Select(row => row.Id)
            .Take(limit ?? int.MaxValue)
            .ToList();

        return LoadLatestByIds(context, firstIds, filter);
    }

    /// <inheritdoc/>
    public async Task<bool> ItemExistsAsync(Guid id)
    {
        var dbContext = await _dbProvider.CreateDbContextAsync().ConfigureAwait(false);
        await using (dbContext.ConfigureAwait(false))
        {
            return await dbContext.BaseItems.AnyAsync(f => f.Id == id).ConfigureAwait(false);
        }
    }

    /// <inheritdoc  />
    public BaseItemDto? RetrieveItem(Guid id)
    {
        if (id.IsEmpty())
        {
            throw new ArgumentException("Guid can't be empty", nameof(id));
        }

        using var context = _dbProvider.CreateDbContext();
        var dbQuery = PrepareItemQuery(context, new()
        {
            DtoOptions = new()
            {
                EnableImages = true
            }
        });
        dbQuery = dbQuery.Include(e => e.TrailerTypes)
            .Include(e => e.Provider)
            .Include(e => e.LockedFields)
            .Include(e => e.UserData)
            .Include(e => e.Images)
            .Include(e => e.LinkedChildEntities)
            .AsSingleQuery();

        var item = dbQuery.FirstOrDefault(e => e.Id == id);
        if (item is null)
        {
            return null;
        }

        return DeserializeBaseItem(item);
    }

    /// <inheritdoc />
    public bool GetIsPlayed(User user, Guid id, bool recursive)
    {
        using var dbContext = _dbProvider.CreateDbContext();

        if (recursive)
        {
            var descendantIds = DescendantQueryHelper.GetAllDescendantIds(dbContext, id);

            return dbContext.BaseItems
                    .Where(e => descendantIds.Contains(e.Id) && !e.IsFolder && !e.IsVirtualItem)
                    .All(BuildLeafIsPlayedFilter(dbContext, user.Id));
        }

        return dbContext.BaseItems.Where(e => e.ParentId == id).All(BuildLeafIsPlayedFilter(dbContext, user.Id));
    }

    /// <inheritdoc />
    public QueryFiltersLegacy GetQueryFiltersLegacy(InternalItemsQuery filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        PrepareFilterQuery(filter);

        using var context = _dbProvider.CreateDbContext();
        var baseQuery = PrepareItemQuery(context, filter);
        baseQuery = TranslateQuery(baseQuery, context, filter);

        var matchingItemIds = baseQuery.Select(e => e.Id);

        var years = baseQuery
            .Where(e => e.ProductionYear != null && e.ProductionYear > 0)
            .Select(e => e.ProductionYear!.Value)
            .Distinct()
            .OrderBy(y => y)
            .ToArray();

        var officialRatings = baseQuery
            .Where(e => e.OfficialRating != null && e.OfficialRating != string.Empty)
            .Select(e => e.OfficialRating!)
            .Distinct()
            .OrderBy(r => r)
            .ToArray();

        var tags = context.ItemValuesMap
            .Join(
                context.ItemValues,
                ivm => ivm.ItemValueId,
                iv => iv.ItemValueId,
                (ivm, iv) => new { ivm.ItemId, iv.Type, iv.CleanValue, iv.Value })
            .Where(iv => iv.Type == ItemValueType.Tags)
            .Where(iv => matchingItemIds.Contains(iv.ItemId))
            .GroupBy(iv => iv.CleanValue)
            .Select(g => g.Min(iv => iv.Value))
            .OrderBy(t => t)
            .ToArray();

        var genres = context.ItemValuesMap
            .Join(
                context.ItemValues,
                ivm => ivm.ItemValueId,
                iv => iv.ItemValueId,
                (ivm, iv) => new { ivm.ItemId, iv.Type, iv.CleanValue, iv.Value })
            .Where(iv => iv.Type == ItemValueType.Genre)
            .Where(iv => matchingItemIds.Contains(iv.ItemId))
            .GroupBy(iv => iv.CleanValue)
            .Select(g => g.Min(iv => iv.Value))
            .OrderBy(g => g)
            .ToArray();

        return new QueryFiltersLegacy
        {
            Years = years,
            OfficialRatings = officialRatings,
            Tags = tags,
            Genres = genres
        };
    }
}
