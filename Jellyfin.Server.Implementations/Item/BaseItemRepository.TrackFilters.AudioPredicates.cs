#pragma warning disable RS0030 // Do not use banned APIs

using System;
using System.Linq;
using System.Linq.Expressions;
using Jellyfin.Database.Implementations.Entities;
using MediaBrowser.Controller.Entities;
using BaseItemEntity = Jellyfin.Database.Implementations.Entities.BaseItemEntity;

namespace Jellyfin.Server.Implementations.Item;

public sealed partial class BaseItemRepository
{
    private static Expression<Func<BaseItemEntity, bool>> BuildAudioLanguagePredicate(InternalItemsQuery filter, IQueryable<Guid> versionsWithAudio, IQueryable<Guid> foldersWithAudio)
    {
        return e =>
                (!e.IsFolder && (e.MediaStreams!.Any(f => f.StreamType == MediaStreamTypeEntity.Audio
                    && (filter.AudioLanguages.Contains(f.Language) || (filter.AudioLanguages.Contains("und") && string.IsNullOrEmpty(f.Language))))
                    || versionsWithAudio.Contains(e.Id)))
                || (e.IsFolder && foldersWithAudio.Contains(e.Id));
    }
}
