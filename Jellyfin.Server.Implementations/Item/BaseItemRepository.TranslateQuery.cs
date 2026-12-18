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
    private static readonly IReadOnlyList<char> SearchWildcardTerms = ['%', '_', '[', ']', '^'];

    private static readonly string ImdbProviderName = MetadataProvider.Imdb.ToString().ToLowerInvariant();
    private static readonly string TmdbProviderName = MetadataProvider.Tmdb.ToString().ToLowerInvariant();
    private static readonly string TvdbProviderName = MetadataProvider.Tvdb.ToString().ToLowerInvariant();

    // A fresh expression per access: EF rejects a query tree that reuses one lambda parameter
    // instance across several lambdas, and this filter is combined into a tree more than once.
    private static Expression<Func<BaseItemEntity, bool>> IsFolderFilter => e => e.IsFolder;

    // Shared by the isPlayed filter and the IsPlayed/IsUnplayed ordering so the two cannot disagree.
    private Expression<Func<BaseItemEntity, bool>> BuildIsPlayedFilter(JellyfinDbContext context, User user)
    {
        // Folders (Series, Seasons, BoxSets, albums, ...) carry no played state of their own and count
        // as played once no descendant is left unplayed.
        var unplayedLeafItems = GetAccessFilteredLeafItemsQuery(context, user)
            .Where(BuildLeafIsPlayedFilter(context, user.Id).Not());

        return IsFolderFilter.And(BuildHasDescendantFilter(context, unplayedLeafItems).Not())
            .Or(IsFolderFilter.Not().And(BuildLeafIsPlayedFilter(context, user.Id)));
    }

    private static Expression<Func<BaseItemEntity, bool>> BuildLeafIsPlayedFilter(JellyfinDbContext context, Guid userId)
    {
        var playedItemIds = context.UserData
            .Where(ud => ud.UserId == userId && ud.Played)
            .Select(ud => ud.ItemId);

        // The primaries of every version group holding a played row, whichever version carries it.
        var playedGroupIds = context.BaseItems
            .Where(v => v.PrimaryVersionId != null
                && context.UserData.Any(ud => ud.UserId == userId
                    && ud.Played
                    && (ud.ItemId == v.Id || ud.ItemId == v.PrimaryVersionId)))
            .Select(v => v.PrimaryVersionId!.Value);

        return e => playedItemIds.Contains(e.Id)
            || playedGroupIds.Contains(e.Id)
            || (e.PrimaryVersionId != null && playedGroupIds.Contains(e.PrimaryVersionId.Value));
    }

    // "und" is the language filters' stand-in for a track that declares no language at all.
    private static string NormalizeLanguage(string language)
        => string.Equals(language, "und", StringComparison.OrdinalIgnoreCase) ? "und" : language;

    // The primary versions whose alternate version satisfies a dimension bound. Anchored on
    // PrimaryVersionId so the filtered index carries it rather than a scan of every item.
    private static IQueryable<Guid> VersionsMatchingDimension(JellyfinDbContext context, Expression<Func<BaseItemEntity, bool>> bound)
        => context.BaseItems
            .Where(v => v.PrimaryVersionId != null)
            .Where(bound)
            .Select(v => v.PrimaryVersionId!.Value);

    /// <inheritdoc />
    public IQueryable<BaseItemEntity> TranslateQuery(
        IQueryable<BaseItemEntity> baseQuery,
        JellyfinDbContext context,
        InternalItemsQuery filter)
    {
        var minWidth = filter.MinWidth;
        var maxWidth = filter.MaxWidth;
        var now = DateTime.UtcNow;

        baseQuery = ApplyResolutionFilters(baseQuery, context, filter);

        // Same reasoning as the resolution filter: a dimension bound is met if any version meets it.
        if (minWidth.HasValue)
        {
            var versionsWideEnough = VersionsMatchingDimension(context, v => v.Width >= minWidth);
            baseQuery = baseQuery.Where(e => e.Width >= minWidth || versionsWideEnough.Contains(e.Id));
        }

        if (filter.MinHeight.HasValue)
        {
            var minHeight = filter.MinHeight;
            var versionsTallEnough = VersionsMatchingDimension(context, v => v.Height >= minHeight);
            baseQuery = baseQuery.Where(e => e.Height >= minHeight || versionsTallEnough.Contains(e.Id));
        }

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

        if (filter.IsLocked.HasValue)
        {
            baseQuery = baseQuery.Where(e => e.IsLocked == filter.IsLocked);
        }

        var tags = filter.Tags.ToList();
        var excludeTags = filter.ExcludeTags.ToList();

        baseQuery = ApplyMovieAndSeriesFilters(baseQuery, filter);

        AddCategoryTags(filter, tags, excludeTags);

        baseQuery = ApplySearchTermFilter(baseQuery, filter);

        if (filter.IsFolder.HasValue)
        {
            baseQuery = baseQuery.Where(e => e.IsFolder == filter.IsFolder);
        }

        var includeTypes = filter.IncludeItemTypes;

        // Only specify excluded types if no included types are specified
        baseQuery = ApplyItemTypeFilters(baseQuery, filter, includeTypes);

        baseQuery = ApplyIdentityFilters(baseQuery, filter);

        baseQuery = ApplyIndexAndCreatedFilters(baseQuery, filter);

        baseQuery = ApplyDateRangeFilters(baseQuery, filter, now);

        baseQuery = ApplyPersonAndNameFilters(baseQuery, context, filter);

        // When box set collapsing is active, defer name-range filters to after the collapse.
        // Otherwise, items are filtered by their own name but then collapsed into a BoxSet
        // whose name may fall in a different range (e.g. "21 Jump Street" is under "#"
        // but its BoxSet "Jump Street Collection" should appear under "J").
        if (filter.CollapseBoxSetItems != true)
        {
            baseQuery = ApplyNameFilters(baseQuery, filter);
        }

        baseQuery = ApplyImageAndPlayedFilters(baseQuery, context, filter);

        baseQuery = ApplyResumableFilter(baseQuery, context, filter);

        baseQuery = ApplyArtistAndGenreFilters(baseQuery, context, filter);

        baseQuery = ApplyTagFilters(baseQuery, tags, excludeTags);

        baseQuery = ApplyStudioAndRatingFilters(baseQuery, context, filter);

        baseQuery = ApplyOwnershipFilters(baseQuery, context, filter);

        baseQuery = ApplyMissingTrackLanguageFilters(baseQuery, context, filter);

        baseQuery = ApplyTrackPresenceFilters(baseQuery, context, filter);

        baseQuery = ApplyChapterImageFilters(baseQuery, context, filter);

        baseQuery = ApplyDeadItemFilters(baseQuery, context, filter);

        baseQuery = ApplyItemStateFilters(baseQuery, filter, now);

        baseQuery = ApplyProviderIdFilters(baseQuery, filter);

        baseQuery = ApplyTopParentFiltering(context, baseQuery, filter);

        baseQuery = ApplyAncestryFilters(baseQuery, context, filter);

        baseQuery = ApplyInheritedTagFilters(baseQuery, context, filter, includeTypes);

        baseQuery = ApplyItemDataFilters(baseQuery, context, filter);

        baseQuery = ApplyExtrasFilters(baseQuery, context, filter);

        baseQuery = ApplyAiredDuringSeasonFilter(baseQuery, filter);

        return baseQuery;
    }
}
