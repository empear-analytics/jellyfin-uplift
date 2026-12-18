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
            }
            else
            {
                // Not-resumable queries operate on primaries only.
                var resumableMovieIds = inProgress
                    .Join(context.BaseItems, ud => ud.ItemId, bi => bi.Id, (ud, bi) => bi.PrimaryVersionId ?? bi.Id);

                baseQuery = baseQuery.Where(IsFolderFilter.And(folderIsResumableFilter.Not())
                    .Or(IsFolderFilter.Not().And(e => !resumableMovieIds.Contains(e.Id))));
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

        if (filter.HasImdbId.HasValue)
        {
            baseQuery = filter.HasImdbId.Value
                ? baseQuery.Where(e => e.Provider!.Any(f => f.ProviderId.ToLower() == ImdbProviderName))
                : baseQuery.Where(e => e.Provider!.All(f => f.ProviderId.ToLower() != ImdbProviderName));
        }

        if (filter.HasTmdbId.HasValue)
        {
            baseQuery = filter.HasTmdbId.Value
                ? baseQuery.Where(e => e.Provider!.Any(f => f.ProviderId.ToLower() == TmdbProviderName))
                : baseQuery.Where(e => e.Provider!.All(f => f.ProviderId.ToLower() != TmdbProviderName));
        }

        if (filter.HasTvdbId.HasValue)
        {
            baseQuery = filter.HasTvdbId.Value
                ? baseQuery.Where(e => e.Provider!.Any(f => f.ProviderId.ToLower() == TvdbProviderName))
                : baseQuery.Where(e => e.Provider!.All(f => f.ProviderId.ToLower() != TvdbProviderName));
        }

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

        if (filter.IsDeadStudio.HasValue && filter.IsDeadStudio.Value)
        {
            baseQuery = baseQuery
                    .Where(e => !context.ItemValues.Where(f => _getStudiosValueTypes.Contains(f.Type)).Any(f => f.Value == e.Name));
        }

        if (filter.IsDeadGenre.HasValue && filter.IsDeadGenre.Value)
        {
            baseQuery = baseQuery
                    .Where(e => !context.ItemValues.Where(f => _getGenreValueTypes.Contains(f.Type)).Any(f => f.Value == e.Name));
        }

        if (filter.IsDeadPerson.HasValue && filter.IsDeadPerson.Value)
        {
            baseQuery = baseQuery
                .Where(e => !context.Peoples.Any(f => f.Name == e.Name));
        }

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
                baseQuery = baseQuery
                    .Where(e =>
                        (!e.IsFolder && !e.MediaStreams!.Any(f => f.StreamType == MediaStreamTypeEntity.Subtitle)
                            && !versionsWithSubtitles.Contains(e.Id))
                        || (e.IsFolder && !foldersWithSubtitles.Contains(e.Id)));
            }
        }

        if (filter.SubtitleLanguages.Count > 0)
        {
            var criteria = new HasMediaStreamType(MediaStreamTypeEntity.Subtitle, filter.SubtitleLanguages);
            var versionsWithSubtitles = DescendantQueryHelper.GetPrimaryVersionIdsMatching(context, criteria);
            var foldersWithSubtitles = DescendantQueryHelper.GetFolderIdsMatching(context, criteria);
            baseQuery = baseQuery
                .Where(e =>
                    (!e.IsFolder && (e.MediaStreams!.Any(f => f.StreamType == MediaStreamTypeEntity.Subtitle
                        && (filter.SubtitleLanguages.Contains(f.Language) || (filter.SubtitleLanguages.Contains("und") && string.IsNullOrEmpty(f.Language))))
                        || versionsWithSubtitles.Contains(e.Id)))
                    || (e.IsFolder && foldersWithSubtitles.Contains(e.Id)));
        }

        if (filter.AudioLanguages.Count > 0)
        {
            var criteria = new HasMediaStreamType(MediaStreamTypeEntity.Audio, filter.AudioLanguages);
            var versionsWithAudio = DescendantQueryHelper.GetPrimaryVersionIdsMatching(context, criteria);
            var foldersWithAudio = DescendantQueryHelper.GetFolderIdsMatching(context, criteria);
            baseQuery = baseQuery
                .Where(e =>
                    (!e.IsFolder && (e.MediaStreams!.Any(f => f.StreamType == MediaStreamTypeEntity.Audio
                        && (filter.AudioLanguages.Contains(f.Language) || (filter.AudioLanguages.Contains("und") && string.IsNullOrEmpty(f.Language))))
                        || versionsWithAudio.Contains(e.Id)))
                    || (e.IsFolder && foldersWithAudio.Contains(e.Id)));
        }

        return baseQuery;
    }

    private static IQueryable<BaseItemEntity> ApplyMissingTrackLanguageFilters(IQueryable<BaseItemEntity> baseQuery, JellyfinDbContext context, InternalItemsQuery filter)
    {
        if (!string.IsNullOrWhiteSpace(filter.HasNoAudioTrackWithLanguage))
        {
            var lang = NormalizeLanguage(filter.HasNoAudioTrackWithLanguage);
            var undetermined = string.Equals(lang, "und", StringComparison.Ordinal);
            var criteria = new HasMediaStreamType(MediaStreamTypeEntity.Audio, lang);
            // A track only an alternate version carries still belongs to the item a caller sees, so the
            // item's own streams alone do not decide this. Same for every stream filter below.
            var versionsWithAudio = DescendantQueryHelper.GetPrimaryVersionIdsMatching(context, criteria);
            var foldersWithAudio = DescendantQueryHelper.GetFolderIdsMatching(context, criteria);

            baseQuery = baseQuery
                .Where(e =>
                    (!e.IsFolder
                        && !e.MediaStreams!.Any(ms => ms.StreamType == MediaStreamTypeEntity.Audio
                            && (ms.Language == lang || (undetermined && string.IsNullOrEmpty(ms.Language))))
                        && !versionsWithAudio.Contains(e.Id))
                    || (e.IsFolder && !foldersWithAudio.Contains(e.Id)));
        }

        if (!string.IsNullOrWhiteSpace(filter.HasNoInternalSubtitleTrackWithLanguage))
        {
            var lang = NormalizeLanguage(filter.HasNoInternalSubtitleTrackWithLanguage);
            var undetermined = string.Equals(lang, "und", StringComparison.Ordinal);
            var criteria = new HasMediaStreamType(MediaStreamTypeEntity.Subtitle, lang, IsExternal: false);
            var versionsWithSubtitles = DescendantQueryHelper.GetPrimaryVersionIdsMatching(context, criteria);
            var foldersWithSubtitles = DescendantQueryHelper.GetFolderIdsMatching(context, criteria);

            baseQuery = baseQuery
                .Where(e =>
                    (!e.IsFolder
                        && !e.MediaStreams!.Any(ms => ms.StreamType == MediaStreamTypeEntity.Subtitle && !ms.IsExternal
                            && (ms.Language == lang || (undetermined && string.IsNullOrEmpty(ms.Language))))
                        && !versionsWithSubtitles.Contains(e.Id))
                    || (e.IsFolder && !foldersWithSubtitles.Contains(e.Id)));
        }

        if (!string.IsNullOrWhiteSpace(filter.HasNoExternalSubtitleTrackWithLanguage))
        {
            var lang = NormalizeLanguage(filter.HasNoExternalSubtitleTrackWithLanguage);
            var undetermined = string.Equals(lang, "und", StringComparison.Ordinal);
            var criteria = new HasMediaStreamType(MediaStreamTypeEntity.Subtitle, lang, IsExternal: true);
            var versionsWithSubtitles = DescendantQueryHelper.GetPrimaryVersionIdsMatching(context, criteria);
            var foldersWithSubtitles = DescendantQueryHelper.GetFolderIdsMatching(context, criteria);

            baseQuery = baseQuery
                .Where(e =>
                    (!e.IsFolder
                        && !e.MediaStreams!.Any(ms => ms.StreamType == MediaStreamTypeEntity.Subtitle && ms.IsExternal
                            && (ms.Language == lang || (undetermined && string.IsNullOrEmpty(ms.Language))))
                        && !versionsWithSubtitles.Contains(e.Id))
                    || (e.IsFolder && !foldersWithSubtitles.Contains(e.Id)));
        }

        if (!string.IsNullOrWhiteSpace(filter.HasNoSubtitleTrackWithLanguage))
        {
            var lang = NormalizeLanguage(filter.HasNoSubtitleTrackWithLanguage);
            var undetermined = string.Equals(lang, "und", StringComparison.Ordinal);
            var criteria = new HasMediaStreamType(MediaStreamTypeEntity.Subtitle, lang);
            var versionsWithSubtitles = DescendantQueryHelper.GetPrimaryVersionIdsMatching(context, criteria);
            var foldersWithSubtitles = DescendantQueryHelper.GetFolderIdsMatching(context, criteria);

            baseQuery = baseQuery
                .Where(e =>
                    (!e.IsFolder
                        && !e.MediaStreams!.Any(ms => ms.StreamType == MediaStreamTypeEntity.Subtitle
                            && (ms.Language == lang || (undetermined && string.IsNullOrEmpty(ms.Language))))
                        && !versionsWithSubtitles.Contains(e.Id))
                    || (e.IsFolder && !foldersWithSubtitles.Contains(e.Id)));
        }

        return baseQuery;
    }
}
