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
    private static bool IsGeneralItemQuery(InternalItemsQuery filter)
    {
        return filter.OwnerIds.Length == 0 && filter.ExtraTypes.Length == 0 && !filter.IncludeOwnedItems;
    }

    private static bool HidesAlternateVersions(InternalItemsQuery filter)
    {
        return filter.IsResumable != true && !filter.IncludeAlternateVersions;
    }

    private static IQueryable<BaseItemEntity> ApplyGeneralItemFilters(IQueryable<BaseItemEntity> baseQuery, JellyfinDbContext context, InternalItemsQuery filter)
    {
        // Exclude owned non-extra items from general queries.
        // Extras (trailers, etc.) have OwnerId set but also have ExtraType set - keep those.
        baseQuery = baseQuery.Where(e => e.OwnerId == null || e.ExtraType != null);

        // Alternate versions (PrimaryVersionId set) are normally hidden behind their primary, but
        // resume queries keep them so the actually-played version can surface instead of collapsing
        // onto the primary, and the library scan keeps them so a merged version is not mistaken for
        // a new item.
        if (HidesAlternateVersions(filter))
        {
            baseQuery = ApplyAlternateVersionFiltering(context, baseQuery);
        }

        return baseQuery;
    }
}
