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
    private static IQueryable<BaseItemEntity> ApplyAudioLanguageFilter(IQueryable<BaseItemEntity> baseQuery, JellyfinDbContext context, InternalItemsQuery filter)
    {
        if (filter.AudioLanguages.Count > 0)
        {
            var criteria = new HasMediaStreamType(MediaStreamTypeEntity.Audio, filter.AudioLanguages);
            var versionsWithAudio = DescendantQueryHelper.GetPrimaryVersionIdsMatching(context, criteria);
            var foldersWithAudio = DescendantQueryHelper.GetFolderIdsMatching(context, criteria);
            baseQuery = baseQuery.Where(BuildAudioLanguagePredicate(filter, versionsWithAudio, foldersWithAudio));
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
            baseQuery = baseQuery.Where(BuildSubtitleLanguagePredicate(filter, versionsWithSubtitles, foldersWithSubtitles));
        }

        return baseQuery;
    }
}
