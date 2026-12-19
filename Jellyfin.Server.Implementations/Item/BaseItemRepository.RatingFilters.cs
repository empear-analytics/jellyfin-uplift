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
    private static IQueryable<BaseItemEntity> ApplyRatingPresenceFilters(IQueryable<BaseItemEntity> baseQuery, JellyfinDbContext context, InternalItemsQuery filter)
    {
        if (filter.HasOfficialRating.HasValue)
        {
            Expression<Func<BaseItemEntity, bool>> hasRating =
                e => e.OfficialRating != null && e.OfficialRating != string.Empty;

            baseQuery = filter.HasOfficialRating.Value
                ? baseQuery.WhereItemOrDescendantMatches(context, hasRating)
                : baseQuery.WhereNeitherItemNorDescendantMatches(context, hasRating);
        }

        if (filter.HasOverview.HasValue)
        {
            if (filter.HasOverview.Value)
            {
                baseQuery = baseQuery
                    .Where(e => e.Overview != null && e.Overview != string.Empty);
            }
            else
            {
                baseQuery = baseQuery
                    .Where(e => e.Overview == null || e.Overview == string.Empty);
            }
        }

        return baseQuery;
    }

    private static Expression<Func<BaseItemEntity, bool>>? BuildMinParentalRatingFilter(InternalItemsQuery filter)
    {
        Expression<Func<BaseItemEntity, bool>>? minParentalRatingFilter = null;
        if (filter.MinParentalRating != null)
        {
            var min = filter.MinParentalRating;
            var minScore = min.Score;
            var minSubScore = min.SubScore ?? 0;

            minParentalRatingFilter = e =>
                e.InheritedParentalRatingValue == null ||
                e.InheritedParentalRatingValue > minScore ||
                (e.InheritedParentalRatingValue == minScore && (e.InheritedParentalRatingSubValue ?? 0) >= minSubScore);
        }

        return minParentalRatingFilter;
    }

    private static IQueryable<BaseItemEntity> ApplyBlockedUnratedFilter(IQueryable<BaseItemEntity> baseQuery, InternalItemsQuery filter, Expression<Func<BaseItemEntity, bool>>? minParentalRatingFilter, Expression<Func<BaseItemEntity, bool>>? maxParentalRatingFilter)
    {
        var unratedItemTypes = filter.BlockUnratedItems.Select(f => f.ToString()).ToArray();
        Expression<Func<BaseItemEntity, bool>> unratedItemFilter = e => e.InheritedParentalRatingValue != null || !unratedItemTypes.Contains(e.UnratedType);

        if (minParentalRatingFilter != null && maxParentalRatingFilter != null)
        {
            baseQuery = baseQuery.Where(unratedItemFilter.And(minParentalRatingFilter.And(maxParentalRatingFilter)));
        }
        else if (minParentalRatingFilter != null)
        {
            baseQuery = baseQuery.Where(unratedItemFilter.And(minParentalRatingFilter));
        }
        else if (maxParentalRatingFilter != null)
        {
            baseQuery = baseQuery.Where(unratedItemFilter.And(maxParentalRatingFilter));
        }
        else
        {
            baseQuery = baseQuery.Where(unratedItemFilter);
        }

        return baseQuery;
    }

    private static IQueryable<BaseItemEntity> ApplyParentalRatingBounds(IQueryable<BaseItemEntity> baseQuery, Expression<Func<BaseItemEntity, bool>>? minParentalRatingFilter, Expression<Func<BaseItemEntity, bool>>? maxParentalRatingFilter)
    {
        if (minParentalRatingFilter != null)
        {
            baseQuery = baseQuery.Where(minParentalRatingFilter);
        }

        if (maxParentalRatingFilter != null)
        {
            baseQuery = baseQuery.Where(maxParentalRatingFilter);
        }

        return baseQuery;
    }

    private static bool HasParentalRatingBound(Expression<Func<BaseItemEntity, bool>>? minParentalRatingFilter, Expression<Func<BaseItemEntity, bool>>? maxParentalRatingFilter)
    {
        return minParentalRatingFilter != null || maxParentalRatingFilter != null;
    }
}
