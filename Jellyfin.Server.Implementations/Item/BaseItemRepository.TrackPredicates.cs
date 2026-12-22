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
    private static Expression<Func<BaseItemEntity, bool>> BuildSubtitleLanguagePredicate(InternalItemsQuery filter, IQueryable<Guid> versionsWithSubtitles, IQueryable<Guid> foldersWithSubtitles)
    {
        return e =>
                (!e.IsFolder && (e.MediaStreams!.Any(f => f.StreamType == MediaStreamTypeEntity.Subtitle
                    && (filter.SubtitleLanguages.Contains(f.Language) || (filter.SubtitleLanguages.Contains("und") && string.IsNullOrEmpty(f.Language))))
                    || versionsWithSubtitles.Contains(e.Id)))
                || (e.IsFolder && foldersWithSubtitles.Contains(e.Id));
    }

    private static Expression<Func<BaseItemEntity, bool>> BuildNoAudioTrackPredicate(string lang, bool undetermined, IQueryable<Guid> versionsWithAudio, IQueryable<Guid> foldersWithAudio)
    {
        return e =>
                (!e.IsFolder
                    && !e.MediaStreams!.Any(ms => ms.StreamType == MediaStreamTypeEntity.Audio
                        && (ms.Language == lang || (undetermined && string.IsNullOrEmpty(ms.Language))))
                    && !versionsWithAudio.Contains(e.Id))
                || (e.IsFolder && !foldersWithAudio.Contains(e.Id));
    }

    private static Expression<Func<BaseItemEntity, bool>> BuildNoInternalSubtitleTrackPredicate(string lang, bool undetermined, IQueryable<Guid> versionsWithSubtitles, IQueryable<Guid> foldersWithSubtitles)
    {
        Expression<Func<BaseItemEntity, bool>> itemWithoutTrack = e =>
                !e.IsFolder
                    && !e.MediaStreams!.Any(ms => ms.StreamType == MediaStreamTypeEntity.Subtitle && !ms.IsExternal
                        && (ms.Language == lang || (undetermined && string.IsNullOrEmpty(ms.Language))))
                    && !versionsWithSubtitles.Contains(e.Id);

        return itemWithoutTrack.Or(BuildFolderWithoutTrackPredicate(foldersWithSubtitles));
    }

    private static Expression<Func<BaseItemEntity, bool>> BuildNoExternalSubtitleTrackPredicate(string lang, bool undetermined, IQueryable<Guid> versionsWithSubtitles, IQueryable<Guid> foldersWithSubtitles)
    {
        Expression<Func<BaseItemEntity, bool>> itemWithoutTrack = e =>
                !e.IsFolder
                    && !e.MediaStreams!.Any(ms => ms.StreamType == MediaStreamTypeEntity.Subtitle && ms.IsExternal
                        && (ms.Language == lang || (undetermined && string.IsNullOrEmpty(ms.Language))))
                    && !versionsWithSubtitles.Contains(e.Id);

        return itemWithoutTrack.Or(BuildFolderWithoutTrackPredicate(foldersWithSubtitles));
    }

    private static Expression<Func<BaseItemEntity, bool>> BuildNoSubtitleTrackPredicate(string lang, bool undetermined, IQueryable<Guid> versionsWithSubtitles, IQueryable<Guid> foldersWithSubtitles)
    {
        return e =>
                (!e.IsFolder
                    && !e.MediaStreams!.Any(ms => ms.StreamType == MediaStreamTypeEntity.Subtitle
                        && (ms.Language == lang || (undetermined && string.IsNullOrEmpty(ms.Language))))
                    && !versionsWithSubtitles.Contains(e.Id))
                || (e.IsFolder && !foldersWithSubtitles.Contains(e.Id));
    }

    private static Expression<Func<BaseItemEntity, bool>> BuildFolderWithoutTrackPredicate(IQueryable<Guid> foldersWithTrack)
    {
        return e => e.IsFolder && !foldersWithTrack.Contains(e.Id);
    }
}
