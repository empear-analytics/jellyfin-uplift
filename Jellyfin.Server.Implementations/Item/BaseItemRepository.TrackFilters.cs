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
    private static IQueryable<BaseItemEntity> ApplyNoSubtitleTrackLanguageFilter(IQueryable<BaseItemEntity> baseQuery, JellyfinDbContext context, InternalItemsQuery filter)
    {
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

    private static IQueryable<BaseItemEntity> ApplyNoExternalSubtitleTrackLanguageFilter(IQueryable<BaseItemEntity> baseQuery, JellyfinDbContext context, InternalItemsQuery filter)
    {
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

        return baseQuery;
    }

    private static IQueryable<BaseItemEntity> ApplyNoInternalSubtitleTrackLanguageFilter(IQueryable<BaseItemEntity> baseQuery, JellyfinDbContext context, InternalItemsQuery filter)
    {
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

        return baseQuery;
    }

    private static IQueryable<BaseItemEntity> ApplyNoAudioTrackLanguageFilter(IQueryable<BaseItemEntity> baseQuery, JellyfinDbContext context, InternalItemsQuery filter)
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

        return baseQuery;
    }

    private static IQueryable<BaseItemEntity> ApplyAudioLanguageFilter(IQueryable<BaseItemEntity> baseQuery, JellyfinDbContext context, InternalItemsQuery filter)
    {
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

    private static IQueryable<BaseItemEntity> ApplySubtitleLanguageFilter(IQueryable<BaseItemEntity> baseQuery, JellyfinDbContext context, InternalItemsQuery filter)
    {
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

        return baseQuery;
    }
}
