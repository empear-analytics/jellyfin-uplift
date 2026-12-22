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
    private static IQueryable<BaseItemEntity> ApplyResolutionFilters(IQueryable<BaseItemEntity> baseQuery, JellyfinDbContext context, InternalItemsQuery filter)
    {
        const int HDWidth = 1200;
        const int UHDWidth = 3800;
        const int UHDHeight = 2100;

        if (filter.IsHD.HasValue || filter.Is4K.HasValue)
        {
            var buckets = SelectResolutionBuckets(filter);
            var includeSD = buckets.IncludeSD;
            var includeHD = buckets.IncludeHD;
            var include4K = buckets.Include4K;

            // A 4K remux of an SD primary is a version of the same item, so the bucket a caller filters
            // on is the best any of the item's versions offers, not just the primary file's. Three sets,
            // because a bucket is as much about what the version group does not have as what it does, and
            // because an unprobed primary can still be placed by a version that does carry dimensions.
            // The filtered PrimaryVersionId index keeps all three to the few items that have versions.
            var versionsSd = VersionsMatchingDimension(context, v => v.Width > 0 && v.Width < HDWidth);
            var versionsHd = VersionsMatchingDimension(context, v => v.Width >= HDWidth);
            var versions4K = VersionsMatchingDimension(context, v => v.Width >= UHDWidth || v.Height >= UHDHeight);

            // Only the SD test needs the Width > 0 guard against a row with no dimensions: such a row
            // cannot reach the HD or 4K bound anyway, and EF lowers the HD bucket's negated "not itself
            // 4K" guard to CASE WHEN ... THEN 0 ELSE 1, which already reads unknown as not 4K rather
            // than propagating a null. Folders (Series, BoxSets) answer on their descendants, bucketed
            // exactly as a top-level item is so that the two cannot disagree; the navigation properties
            // (a.Item, lc.Child) give EXISTS + JOIN rather than nested IN (SELECT ...).
            baseQuery = baseQuery.Where(BuildResolutionPredicate(context, new ResolutionScope(includeSD, includeHD, include4K, versionsSd, versionsHd, versions4K)));
        }

        return baseQuery;
    }

    private static IQueryable<BaseItemEntity> ApplyMaxDimensionFilters(IQueryable<BaseItemEntity> baseQuery, JellyfinDbContext context, InternalItemsQuery filter, int? maxWidth)
    {
        // An upper bound inverts that: it is met only if no version breaches it, since the item's
        // resolution is the best its version group offers.
        if (maxWidth.HasValue)
        {
            var versionsTooWide = VersionsMatchingDimension(context, v => v.Width > maxWidth);
            baseQuery = baseQuery.Where(e => e.Width <= maxWidth && !versionsTooWide.Contains(e.Id));
        }

        if (filter.MaxHeight.HasValue)
        {
            var maxHeight = filter.MaxHeight;
            var versionsTooTall = VersionsMatchingDimension(context, v => v.Height > maxHeight);
            baseQuery = baseQuery.Where(e => e.Height <= maxHeight && !versionsTooTall.Contains(e.Id));
        }

        return baseQuery;
    }

    private static ResolutionBuckets SelectResolutionBuckets(InternalItemsQuery filter)
    {
        bool includeSD = false;
        bool includeHD = false;
        bool include4K = false;

        if (filter.IsHD.HasValue && !filter.IsHD.Value)
        {
            includeSD = true;
        }

        if (filter.IsHD.HasValue && filter.IsHD.Value)
        {
            includeHD = true;
        }

        if (filter.Is4K.HasValue && filter.Is4K.Value)
        {
            include4K = true;
        }

        return new ResolutionBuckets(includeSD, includeHD, include4K);
    }

    private static Expression<Func<BaseItemEntity, bool>> BuildResolutionPredicate(JellyfinDbContext context, ResolutionScope scope)
    {
        const int HDWidth = 1200;
        const int UHDWidth = 3800;
        const int UHDHeight = 2100;
        var includeSD = scope.IncludeSD;
        var includeHD = scope.IncludeHD;
        var include4K = scope.Include4K;
        var versionsSd = scope.VersionsSd;
        var versionsHd = scope.VersionsHd;
        var versions4K = scope.Versions4K;

        return e =>
            (!e.IsFolder
                && ((includeSD
                        && ((e.Width > 0 && e.Width < HDWidth) || versionsSd.Contains(e.Id))
                        && !versionsHd.Contains(e.Id)
                        && !versions4K.Contains(e.Id))
                    || (includeHD
                        && (e.Width >= HDWidth || versionsHd.Contains(e.Id))
                        && !(e.Width >= UHDWidth || e.Height >= UHDHeight)
                        && !versions4K.Contains(e.Id))
                    || (include4K
                        && (e.Width >= UHDWidth || e.Height >= UHDHeight || versions4K.Contains(e.Id)))))
            || (e.IsFolder
                && (e.Children!.Any(a =>
                        (includeSD
                            && ((a.Item.Width > 0 && a.Item.Width < HDWidth) || versionsSd.Contains(a.ItemId))
                            && !versionsHd.Contains(a.ItemId)
                            && !versions4K.Contains(a.ItemId))
                        || (includeHD
                            && (a.Item.Width >= HDWidth || versionsHd.Contains(a.ItemId))
                            && !(a.Item.Width >= UHDWidth || a.Item.Height >= UHDHeight)
                            && !versions4K.Contains(a.ItemId))
                        || (include4K
                            && (a.Item.Width >= UHDWidth || a.Item.Height >= UHDHeight || versions4K.Contains(a.ItemId))))
                    || context.LinkedChildren.Any(lc =>
                        lc.ParentId == e.Id
                        && ((includeSD
                                && ((lc.Child!.Width > 0 && lc.Child!.Width < HDWidth) || versionsSd.Contains(lc.ChildId))
                                && !versionsHd.Contains(lc.ChildId)
                                && !versions4K.Contains(lc.ChildId))
                            || (includeHD
                                && (lc.Child!.Width >= HDWidth || versionsHd.Contains(lc.ChildId))
                                && !(lc.Child!.Width >= UHDWidth || lc.Child!.Height >= UHDHeight)
                                && !versions4K.Contains(lc.ChildId))
                            || (include4K
                                && (lc.Child!.Width >= UHDWidth || lc.Child!.Height >= UHDHeight || versions4K.Contains(lc.ChildId)))))));
    }

    private readonly record struct ResolutionScope(bool IncludeSD, bool IncludeHD, bool Include4K, IQueryable<Guid> VersionsSd, IQueryable<Guid> VersionsHd, IQueryable<Guid> Versions4K);

    private readonly record struct ResolutionBuckets(bool IncludeSD, bool IncludeHD, bool Include4K);
}
