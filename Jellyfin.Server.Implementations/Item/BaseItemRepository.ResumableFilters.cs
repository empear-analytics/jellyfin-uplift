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
    private static IQueryable<BaseItemEntity> ApplyResumableQuery(IQueryable<BaseItemEntity> baseQuery, JellyfinDbContext context, IQueryable<UserData> inProgress, Expression<Func<BaseItemEntity, bool>> folderIsResumableFilter)
    {
        // Resume queries surface the version that was actually played, which may be an alternate.
        // Match each version on its own progress rather than coalescing onto the primary.
        var inProgressIds = inProgress.Select(ud => ud.ItemId);

        baseQuery = baseQuery.Where(folderIsResumableFilter
            .Or(IsFolderFilter.Not().And(e => inProgressIds.Contains(e.Id))));

        // When several versions of the same item are in progress, keep only the most recently played one, use id as tiebreaker.
        // Only in-progress siblings can eliminate a candidate: a version without progress has a NULL max LastPlayedDate,
        // which is never greater and never ties. Restricting the sibling scan to the in-progress set keeps this bounded by
        // the user's Continue Watching count instead of forcing a full BaseItems scan (COALESCE keys are non-indexable) per row.
        // Items in no version group at all have no sibling that could eliminate them, so short-circuit the scan for those.
        baseQuery = baseQuery.Where(e => e.IsFolder
            || (e.PrimaryVersionId == null && !context.BaseItems.Any(a => a.PrimaryVersionId == e.Id))
            || !context.BaseItems
                .Where(s => s.Id != e.Id
                    && inProgressIds.Contains(s.Id)
                    && (s.PrimaryVersionId ?? s.Id) == (e.PrimaryVersionId ?? e.Id))
                .Any(s =>
                    inProgress.Where(su => su.ItemId == s.Id).Max(su => su.LastPlayedDate)
                        > inProgress.Where(eu => eu.ItemId == e.Id).Max(eu => eu.LastPlayedDate)
                    || (inProgress.Where(su => su.ItemId == s.Id).Max(su => su.LastPlayedDate)
                            == inProgress.Where(eu => eu.ItemId == e.Id).Max(eu => eu.LastPlayedDate)
                        && s.Id.CompareTo(e.Id) < 0)));

        return baseQuery;
    }

    private static IQueryable<BaseItemEntity> ApplyNotResumableQuery(IQueryable<BaseItemEntity> baseQuery, JellyfinDbContext context, IQueryable<UserData> inProgress, Expression<Func<BaseItemEntity, bool>> folderIsResumableFilter)
    {
        // Not-resumable queries operate on primaries only.
        var resumableMovieIds = inProgress
            .Join(context.BaseItems, ud => ud.ItemId, bi => bi.Id, (ud, bi) => bi.PrimaryVersionId ?? bi.Id);

        baseQuery = baseQuery.Where(IsFolderFilter.And(folderIsResumableFilter.Not())
            .Or(IsFolderFilter.Not().And(e => !resumableMovieIds.Contains(e.Id))));

        return baseQuery;
    }
}
