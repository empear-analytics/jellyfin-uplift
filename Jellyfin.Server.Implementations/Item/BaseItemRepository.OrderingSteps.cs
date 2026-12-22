#pragma warning disable RS0030 // Do not use banned APIs
#pragma warning disable CA1304 // Specify CultureInfo
#pragma warning disable CA1311 // Specify a culture or use an invariant version
#pragma warning disable CA1862 // Use the 'StringComparison' method overloads to perform case-insensitive string comparisons

using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Extensions;
using Jellyfin.Server.Implementations.Extensions;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Querying;
using Microsoft.EntityFrameworkCore;
using BaseItemEntity = Jellyfin.Database.Implementations.Entities.BaseItemEntity;

namespace Jellyfin.Server.Implementations.Item;

public sealed partial class BaseItemRepository
{
    private static IOrderedQueryable<BaseItemEntity> ApplyNameTiebreak(IOrderedQueryable<BaseItemEntity> orderedQuery, (ItemSortBy OrderBy, SortOrder SortOrder) firstOrdering)
    {
        if (firstOrdering.OrderBy is ItemSortBy.Default or ItemSortBy.SortName)
        {
            orderedQuery = firstOrdering.SortOrder == SortOrder.Ascending
                ? orderedQuery.ThenBy(e => e.Name)
                : orderedQuery.ThenByDescending(e => e.Name);
        }

        return orderedQuery;
    }

    private static IOrderedQueryable<BaseItemEntity> ApplyFirstOrdering(IQueryable<BaseItemEntity> query, IOrderedQueryable<BaseItemEntity>? orderedQuery, (ItemSortBy OrderBy, SortOrder SortOrder) firstOrdering, Expression<Func<BaseItemEntity, object?>> expression)
    {
        if (orderedQuery is null)
        {
            orderedQuery = firstOrdering.SortOrder == SortOrder.Ascending
                ? query.OrderBy(expression)
                : query.OrderByDescending(expression);
        }
        else
        {
            orderedQuery = firstOrdering.SortOrder == SortOrder.Ascending
                ? orderedQuery.ThenBy(expression)
                : orderedQuery.ThenByDescending(expression);
        }

        return orderedQuery;
    }

    private static bool NeedsSortNameTiebreaker(bool hasSearch, (ItemSortBy OrderBy, SortOrder SortOrder)[] orderBy)
    {
        return !hasSearch && (orderBy.Length == 0 || orderBy.All(o => o.OrderBy is not ItemSortBy.SortName and not ItemSortBy.Name));
    }
}
