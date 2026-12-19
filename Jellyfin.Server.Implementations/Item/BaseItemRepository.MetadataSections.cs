#pragma warning disable RS0030 // Do not use banned APIs
#pragma warning disable CA1304 // Specify CultureInfo
#pragma warning disable CA1309 // Use ordinal string comparison
#pragma warning disable CA1311 // Specify a culture or use an invariant version
#pragma warning disable CA1307 // Specify StringComparison for clarity
#pragma warning disable CA1862 // Use the 'StringComparison' method overloads to perform case-insensitive string comparisons

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Linq.Expressions;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.MatchCriteria;
using Jellyfin.Extensions;
using Jellyfin.Server.Implementations.Extensions;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Entities;
using Microsoft.EntityFrameworkCore;
using BaseItemEntity = Jellyfin.Database.Implementations.Entities.BaseItemEntity;

namespace Jellyfin.Server.Implementations.Item;

public sealed partial class BaseItemRepository
{
    private static IQueryable<BaseItemEntity> ApplyExternalIdAndNameFilters(IQueryable<BaseItemEntity> baseQuery, InternalItemsQuery filter)
    {
        if (!string.IsNullOrWhiteSpace(filter.ExternalSeriesId))
        {
            baseQuery = baseQuery.Where(e => e.ExternalSeriesId == filter.ExternalSeriesId);
        }

        if (!string.IsNullOrWhiteSpace(filter.ExternalId))
        {
            baseQuery = baseQuery.Where(e => e.ExternalId == filter.ExternalId);
        }

        if (!string.IsNullOrWhiteSpace(filter.Name))
        {
            var cleanName = filter.Name.GetCleanValue();
            baseQuery = baseQuery.Where(e => e.CleanName == cleanName);
        }

        return baseQuery;
    }

    private static IQueryable<BaseItemEntity> ApplyPersonFilters(IQueryable<BaseItemEntity> baseQuery, JellyfinDbContext context, InternalItemsQuery filter)
    {
        if (filter.PersonIds.Length > 0)
        {
            var peopleEntityIds = context.BaseItems
                .WhereOneOrMany(filter.PersonIds, b => b.Id)
                .Join(
                    context.Peoples,
                    b => b.Name,
                    p => p.Name,
                    (b, p) => p.Id);

            var personTypes = filter.PersonTypes;
            baseQuery = baseQuery
                .Where(e => context.PeopleBaseItemMap
                    .Any(m => m.ItemId == e.Id && peopleEntityIds.Contains(m.PeopleId) && (personTypes.Length == 0 || personTypes.Contains(m.People.PersonType))));
        }

        if (!string.IsNullOrWhiteSpace(filter.Person))
        {
            var personTypes = filter.PersonTypes;
            baseQuery = baseQuery.Where(e => e.Peoples!.Any(f => f.People.Name == filter.Person && (personTypes.Length == 0 || personTypes.Contains(f.People.PersonType))));
        }

        return baseQuery;
    }

    private static IQueryable<BaseItemEntity> ApplyTrailerAndAiringFilters(IQueryable<BaseItemEntity> baseQuery, InternalItemsQuery filter, DateTime now)
    {
        if (filter.TrailerTypes.Length > 0)
        {
            var trailerTypes = filter.TrailerTypes.Select(e => (int)e).ToArray();
            baseQuery = baseQuery.Where(e => e.TrailerTypes!.Any(w => trailerTypes.Contains(w.Id)));
        }

        if (filter.IsAiring.HasValue)
        {
            if (filter.IsAiring.Value)
            {
                baseQuery = baseQuery.Where(e => e.StartDate <= now && e.EndDate >= now);
            }
            else
            {
                baseQuery = baseQuery.Where(e => e.StartDate > now || e.EndDate < now);
            }
        }

        return baseQuery;
    }

    private static IQueryable<BaseItemEntity> ApplyStartAndPremiereDateFilters(IQueryable<BaseItemEntity> baseQuery, InternalItemsQuery filter)
    {
        if (filter.MinStartDate.HasValue)
        {
            baseQuery = baseQuery.Where(e => e.StartDate >= filter.MinStartDate.Value);
        }

        if (filter.MaxStartDate.HasValue)
        {
            baseQuery = baseQuery.Where(e => e.StartDate <= filter.MaxStartDate.Value);
        }

        if (filter.MinPremiereDate.HasValue)
        {
            baseQuery = baseQuery.Where(e => e.PremiereDate >= filter.MinPremiereDate.Value);
        }

        if (filter.MaxPremiereDate.HasValue)
        {
            baseQuery = baseQuery.Where(e => e.PremiereDate <= filter.MaxPremiereDate.Value);
        }

        return baseQuery;
    }

    private static IQueryable<BaseItemEntity> ApplyFavoriteFilters(IQueryable<BaseItemEntity> baseQuery, JellyfinDbContext context, InternalItemsQuery filter)
    {
        if (filter.IsFavoriteOrLiked.HasValue || filter.IsFavorite.HasValue)
        {
            var favoriteIds = context.UserData
                .Where(ud => ud.UserId == filter.User!.Id && ud.IsFavorite)
                .Select(ud => ud.ItemId);

            if (filter.IsFavoriteOrLiked.HasValue)
            {
                baseQuery = filter.IsFavoriteOrLiked.Value
                    ? baseQuery.Where(e => favoriteIds.Contains(e.Id))
                    : baseQuery.Where(e => !favoriteIds.Contains(e.Id));
            }

            if (filter.IsFavorite.HasValue)
            {
                baseQuery = filter.IsFavorite.Value
                    ? baseQuery.Where(e => favoriteIds.Contains(e.Id))
                    : baseQuery.Where(e => !favoriteIds.Contains(e.Id));
            }
        }

        return baseQuery;
    }

    private static IQueryable<BaseItemEntity> ApplyAlbumAndGenreFilters(IQueryable<BaseItemEntity> baseQuery, JellyfinDbContext context, InternalItemsQuery filter)
    {
        if (filter.AlbumIds.Length > 0)
        {
            baseQuery = baseQuery.Where(e => e.ParentId.HasValue && filter.AlbumIds.Contains(e.ParentId.Value));
        }

        if (filter.ExcludeArtistIds.Length > 0)
        {
            baseQuery = baseQuery.WhereReferencedItem(context, [ItemValueType.Artist, ItemValueType.AlbumArtist], filter.ExcludeArtistIds, true);
        }

        if (filter.GenreIds.Count > 0)
        {
            baseQuery = baseQuery.WhereReferencedItem(context, ItemValueType.Genre, filter.GenreIds);
        }

        if (filter.Genres.Count > 0)
        {
            var cleanGenres = filter.Genres.Select(e => e.GetCleanValue()).ToArray().OneOrManyExpressionBuilder<ItemValueMap, string>(f => f.ItemValue.CleanValue);
            baseQuery = baseQuery
                    .Where(e => e.ItemValues!.AsQueryable().Where(f => f.ItemValue.Type == ItemValueType.Genre).Any(cleanGenres));
        }

        return baseQuery;
    }
}
