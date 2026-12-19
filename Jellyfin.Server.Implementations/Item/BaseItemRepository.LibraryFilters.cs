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
    private IQueryable<BaseItemEntity> ApplyResumableFilter(IQueryable<BaseItemEntity> baseQuery, JellyfinDbContext context, InternalItemsQuery filter)
    {
        if (filter.IsResumable.HasValue)
        {
            var userId = filter.User!.Id;
            var isResumable = filter.IsResumable.Value;

            // In-progress user data rows; alternate versions track their own progress.
            var inProgress = context.UserData
                .Where(ud => ud.UserId == userId && ud.PlaybackPositionTicks > 0);

            // Series and Seasons are resumable when a descendant is in progress, or when they hold both
            // played and unplayed descendants (partially watched). Alternate versions keep their own
            // progress, so they count towards the in-progress check but not towards the played/unplayed one.
            var leafItems = GetAccessFilteredLeafItemsQuery(context, filter.User!);
            var inProgressLeafItems = GetAccessFilteredLeafItemsQuery(context, filter.User!, includeOwnedItems: true)
                .Where(e => e.UserData!.Any(ud => ud.UserId == userId && ud.PlaybackPositionTicks > 0));

            // Every other folder kind is a container rather than one continuous piece of media
            var resumableFolderTypes = _resumableFolderKinds
                .Select(kind => _itemTypeLookup.BaseItemKindNames.GetValueOrDefault(kind))
                .ToArray();
            var folderIsResumableFilter = IsFolderFilter.And(e => resumableFolderTypes.Contains(e.Type))
                .And(BuildHasDescendantFilter(context, inProgressLeafItems)
                    .Or(BuildHasDescendantFilter(context, leafItems.Where(BuildLeafIsPlayedFilter(context, userId)))
                        .And(BuildHasDescendantFilter(context, leafItems.Where(BuildLeafIsPlayedFilter(context, userId).Not())))));

            if (isResumable)
            {
                baseQuery = ApplyResumableQuery(baseQuery, context, inProgress, folderIsResumableFilter);
            }
            else
            {
                baseQuery = ApplyNotResumableQuery(baseQuery, context, inProgress, folderIsResumableFilter);
            }
        }

        return baseQuery;
    }

    private static IQueryable<BaseItemEntity> ApplyProviderIdFilters(IQueryable<BaseItemEntity> baseQuery, InternalItemsQuery filter)
    {
        if (filter.ExcludeProviderIds is not null && filter.ExcludeProviderIds.Count > 0)
        {
            baseQuery = baseQuery.WhereExcludeProviderIds(filter.ExcludeProviderIds);
        }

        if (filter.HasAnyProviderId is not null && filter.HasAnyProviderId.Count > 0)
        {
            baseQuery = baseQuery.WhereHasAnyProviderId(filter.HasAnyProviderId);
        }

        if (filter.HasAnyProviderIds is not null && filter.HasAnyProviderIds.Count > 0)
        {
            baseQuery = baseQuery.WhereHasAnyProviderIds(filter.HasAnyProviderIds);
        }

        baseQuery = ApplyKnownProviderIdFilters(baseQuery, filter);

        return baseQuery;
    }

    private static IQueryable<BaseItemEntity> ApplyDeadItemFilters(IQueryable<BaseItemEntity> baseQuery, JellyfinDbContext context, InternalItemsQuery filter)
    {
        if (filter.HasDeadParentId.HasValue && filter.HasDeadParentId.Value)
        {
            baseQuery = baseQuery
                .Where(e => e.ParentId.HasValue && !context.BaseItems.Where(e => e.Id != EF.Constant(PlaceholderId)).Any(f => f.Id == e.ParentId.Value));
        }

        if (filter.IsDeadArtist.HasValue && filter.IsDeadArtist.Value)
        {
            baseQuery = baseQuery
                    .Where(e => !context.ItemValues.Where(f => _getAllArtistsValueTypes.Contains(f.Type)).Any(f => f.Value == e.Name));
        }

        baseQuery = ApplyDeadMetadataFilters(baseQuery, context, filter);

        return baseQuery;
    }

    private static IQueryable<BaseItemEntity> ApplyTrackPresenceFilters(IQueryable<BaseItemEntity> baseQuery, JellyfinDbContext context, InternalItemsQuery filter)
    {
        if (filter.HasSubtitles.HasValue)
        {
            var hasSubtitles = filter.HasSubtitles.Value;
            var criteria = new HasSubtitles();
            var versionsWithSubtitles = DescendantQueryHelper.GetPrimaryVersionIdsMatching(context, criteria);
            var foldersWithSubtitles = DescendantQueryHelper.GetFolderIdsMatching(context, criteria);
            if (hasSubtitles)
            {
                baseQuery = baseQuery
                    .Where(e =>
                        (!e.IsFolder && (e.MediaStreams!.Any(f => f.StreamType == MediaStreamTypeEntity.Subtitle)
                            || versionsWithSubtitles.Contains(e.Id)))
                        || (e.IsFolder && foldersWithSubtitles.Contains(e.Id)));
            }
            else
            {
                baseQuery = baseQuery.Where(BuildNoSubtitlesPredicate(versionsWithSubtitles, foldersWithSubtitles));
            }
        }

        baseQuery = ApplySubtitleLanguageFilter(baseQuery, context, filter);

        baseQuery = ApplyAudioLanguageFilter(baseQuery, context, filter);

        return baseQuery;
    }

    private static IQueryable<BaseItemEntity> ApplyMissingTrackLanguageFilters(IQueryable<BaseItemEntity> baseQuery, JellyfinDbContext context, InternalItemsQuery filter)
    {
        baseQuery = ApplyNoAudioTrackLanguageFilter(baseQuery, context, filter);

        baseQuery = ApplyNoInternalSubtitleTrackLanguageFilter(baseQuery, context, filter);

        baseQuery = ApplyNoExternalSubtitleTrackLanguageFilter(baseQuery, context, filter);

        baseQuery = ApplyNoSubtitleTrackLanguageFilter(baseQuery, context, filter);

        return baseQuery;
    }
}
