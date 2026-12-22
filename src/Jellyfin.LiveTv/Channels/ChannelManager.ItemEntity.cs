#nullable disable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Extensions;
using MediaBrowser.Controller.Channels;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Channels;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;
using Episode = MediaBrowser.Controller.Entities.TV.Episode;
using Movie = MediaBrowser.Controller.Entities.Movies.Movie;
using MusicAlbum = MediaBrowser.Controller.Entities.Audio.MusicAlbum;
using Season = MediaBrowser.Controller.Entities.TV.Season;
using Series = MediaBrowser.Controller.Entities.TV.Series;

namespace Jellyfin.LiveTv.Channels
{
    /// <summary>
    /// The LiveTV channel manager.
    /// </summary>
    public partial class ChannelManager
    {
        private async Task<BaseItem> GetChannelItemEntityAsync(ChannelItemInfo info, IChannel channelProvider, ChannelParent parent, CancellationToken cancellationToken)
        {
            var parentFolderId = parent.ParentFolder.Id;

            bool forceUpdate = false;

            var lookup = GetOrCreateChannelItem(info, channelProvider);
            var item = lookup.Item;
            var isNew = lookup.IsNew;

            var enableMediaProbe = channelProvider is ISupportsMediaProbe;

            ApplyRunTimeTicks(item, info, isNew, enableMediaProbe);

            forceUpdate = ApplyNewOrContainerFields(item, info, isNew, forceUpdate);

            forceUpdate = ApplyArtistsAndTrailerTypes(item, info, forceUpdate);

            forceUpdate = ApplyDateModified(item, info, forceUpdate);

            forceUpdate = ApplyChannelAndParent(item, parent.InternalChannelId, parentFolderId, forceUpdate);

            forceUpdate = ApplySeriesNameAndExternalId(item, info, forceUpdate);

            ApplyAudioVideoFields(item, info);

            forceUpdate = ApplyImageAndLiveStreamTag(item, info, forceUpdate);

            item.OnMetadataChanged();

            if (isNew)
            {
                _libraryManager.CreateItem(item, parent.ParentFolder);

                if (info.People is not null && info.People.Count > 0)
                {
                    await _libraryManager.UpdatePeopleAsync(item, info.People, cancellationToken).ConfigureAwait(false);
                }
            }
            else if (forceUpdate)
            {
                await item.UpdateToRepositoryAsync(ItemUpdateType.None, cancellationToken).ConfigureAwait(false);
            }

            if (IsMediaSourceSaveNeeded(info, new ItemChangeState(isNew, forceUpdate)))
            {
                await SaveChannelMediaSources(item, info, enableMediaProbe).ConfigureAwait(false);
            }

            if (IsRefreshNeeded(item, new ItemChangeState(isNew, forceUpdate)))
            {
                _providerManager.QueueRefresh(item.Id, new MetadataRefreshOptions(new DirectoryService(_fileSystem)), RefreshPriority.Normal);
            }

            return item;
        }

        private ChannelItemLookup GetOrCreateChannelItem(ChannelItemInfo info, IChannel channelProvider)
        {
            if (info.Type == ChannelItemType.Folder)
            {
                return GetOrCreateChannelFolderItem(info, channelProvider);
            }

            if (info.MediaType == ChannelMediaType.Audio)
            {
                return GetOrCreateChannelAudioItem(info, channelProvider);
            }

            return GetOrCreateChannelVideoItem(info, channelProvider);
        }

        private ChannelItemLookup GetOrCreateChannelFolderItem(ChannelItemInfo info, IChannel channelProvider)
        {
            BaseItem item;
            bool isNew;

            item = info.FolderType switch
            {
                ChannelFolderType.MusicAlbum => GetItemById<MusicAlbum>(info.Id, channelProvider.Name, out isNew),
                ChannelFolderType.MusicArtist => GetItemById<MusicArtist>(info.Id, channelProvider.Name, out isNew),
                ChannelFolderType.PhotoAlbum => GetItemById<PhotoAlbum>(info.Id, channelProvider.Name, out isNew),
                ChannelFolderType.Series => GetItemById<Series>(info.Id, channelProvider.Name, out isNew),
                ChannelFolderType.Season => GetItemById<Season>(info.Id, channelProvider.Name, out isNew),
                _ => GetItemById<Folder>(info.Id, channelProvider.Name, out isNew)
            };

            return new ChannelItemLookup(item, isNew);
        }

        private ChannelItemLookup GetOrCreateChannelAudioItem(ChannelItemInfo info, IChannel channelProvider)
        {
            BaseItem item;
            bool isNew;

            item = info.ContentType == ChannelMediaContentType.Podcast
                ? GetItemById<AudioBook>(info.Id, channelProvider.Name, out isNew)
                : GetItemById<Audio>(info.Id, channelProvider.Name, out isNew);

            return new ChannelItemLookup(item, isNew);
        }

        private ChannelItemLookup GetOrCreateChannelVideoItem(ChannelItemInfo info, IChannel channelProvider)
        {
            BaseItem item;
            bool isNew;

            item = info.ContentType switch
            {
                ChannelMediaContentType.Episode => GetItemById<Episode>(info.Id, channelProvider.Name, out isNew),
                ChannelMediaContentType.Movie => GetItemById<Movie>(info.Id, channelProvider.Name, out isNew),
                var x when x == ChannelMediaContentType.Trailer || info.ExtraType == ExtraType.Trailer
                => GetItemById<Trailer>(info.Id, channelProvider.Name, out isNew),
                _ => GetItemById<Video>(info.Id, channelProvider.Name, out isNew)
            };

            return new ChannelItemLookup(item, isNew);
        }

        private bool ApplyNewOrContainerFields(BaseItem item, ChannelItemInfo info, bool isNew, bool forceUpdate)
        {
            if (isNew)
            {
                item.Name = info.Name;
                item.Genres = info.Genres.ToArray();
                item.Studios = info.Studios.ToArray();
                item.CommunityRating = info.CommunityRating;
                item.Overview = info.Overview;
                item.IndexNumber = info.IndexNumber;
                item.ParentIndexNumber = info.ParentIndexNumber;
                item.PremiereDate = info.PremiereDate;
                item.ProductionYear = info.ProductionYear;
                item.ProviderIds = info.ProviderIds;
                item.OfficialRating = info.OfficialRating;
                item.DateCreated = info.DateCreated ?? DateTime.UtcNow;
                item.Tags = info.Tags.ToArray();
                item.OriginalTitle = info.OriginalTitle;
            }
            else if (info.Type == ChannelItemType.Folder && info.FolderType == ChannelFolderType.Container)
            {
                // At least update names of container folders
                if (item.Name != info.Name)
                {
                    item.Name = info.Name;
                    forceUpdate = true;
                }
            }

            return forceUpdate;
        }

        private bool ApplyArtistsAndTrailerTypes(BaseItem item, ChannelItemInfo info, bool forceUpdate)
        {
            if (item is IHasArtist hasArtists)
            {
                hasArtists.Artists = info.Artists.ToArray();
            }

            if (item is IHasAlbumArtist hasAlbumArtists)
            {
                hasAlbumArtists.AlbumArtists = info.AlbumArtists.ToArray();
            }

            if (item is Trailer trailer)
            {
                if (!info.TrailerTypes.SequenceEqual(trailer.TrailerTypes))
                {
                    _logger.LogDebug("Forcing update due to TrailerTypes {0}", item.Name);
                    forceUpdate = true;
                }

                trailer.TrailerTypes = info.TrailerTypes.ToArray();
            }

            return forceUpdate;
        }

        private bool ApplyImageAndLiveStreamTag(BaseItem item, ChannelItemInfo info, bool forceUpdate)
        {
            if (!string.IsNullOrEmpty(info.ImageUrl) && !item.HasImage(ImageType.Primary))
            {
                item.SetImagePath(ImageType.Primary, info.ImageUrl);
                _logger.LogDebug("Forcing update due to ImageUrl {0}", item.Name);
                forceUpdate = true;
            }

            forceUpdate = ApplyLiveStreamTag(item, info, forceUpdate);

            return forceUpdate;
        }

        private bool ApplyLiveStreamTag(BaseItem item, ChannelItemInfo info, bool forceUpdate)
        {
            if (!info.IsLiveStream)
            {
                forceUpdate = RemoveLiveStreamTag(item, forceUpdate);
            }
            else
            {
                forceUpdate = AddLiveStreamTag(item, forceUpdate);
            }

            return forceUpdate;
        }

        private bool RemoveLiveStreamTag(BaseItem item, bool forceUpdate)
        {
            if (item.Tags.Contains("livestream", StringComparison.OrdinalIgnoreCase))
            {
                item.Tags = item.Tags.Except(new[] { "livestream" }, StringComparer.OrdinalIgnoreCase).ToArray();
                _logger.LogDebug("Forcing update due to Tags {0}", item.Name);
                forceUpdate = true;
            }

            return forceUpdate;
        }

        private bool AddLiveStreamTag(BaseItem item, bool forceUpdate)
        {
            if (!item.Tags.Contains("livestream", StringComparison.OrdinalIgnoreCase))
            {
                item.Tags = [.. item.Tags, "livestream"];
                _logger.LogDebug("Forcing update due to Tags {0}", item.Name);
                forceUpdate = true;
            }

            return forceUpdate;
        }

        private bool ApplySeriesNameAndExternalId(BaseItem item, ChannelItemInfo info, bool forceUpdate)
        {
            if (item is IHasSeries hasSeries)
            {
                if (!string.Equals(hasSeries.SeriesName, info.SeriesName, StringComparison.OrdinalIgnoreCase))
                {
                    forceUpdate = true;
                    _logger.LogDebug("Forcing update due to SeriesName {0}", item.Name);
                }

                hasSeries.SeriesName = info.SeriesName;
            }

            if (!string.Equals(item.ExternalId, info.Id, StringComparison.OrdinalIgnoreCase))
            {
                forceUpdate = true;
                _logger.LogDebug("Forcing update due to ExternalId {0}", item.Name);
            }

            item.ExternalId = info.Id;

            return forceUpdate;
        }

        private bool ApplyDateModified(BaseItem item, ChannelItemInfo info, bool forceUpdate)
        {
            if (info.DateModified > item.DateModified)
            {
                item.DateModified = info.DateModified;
                _logger.LogDebug("Forcing update due to DateModified {0}", item.Name);
                forceUpdate = true;
            }

            return forceUpdate;
        }

        private bool ApplyChannelAndParent(BaseItem item, Guid internalChannelId, Guid parentFolderId, bool forceUpdate)
        {
            if (!internalChannelId.Equals(item.ChannelId))
            {
                forceUpdate = true;
                _logger.LogDebug("Forcing update due to ChannelId {0}", item.Name);
            }

            item.ChannelId = internalChannelId;

            if (!item.ParentId.Equals(parentFolderId))
            {
                forceUpdate = true;
                _logger.LogDebug("Forcing update due to parent folder Id {0}", item.Name);
            }

            item.ParentId = parentFolderId;

            return forceUpdate;
        }

        private async Task SaveChannelMediaSources(BaseItem item, ChannelItemInfo info, bool enableMediaProbe)
        {
            if (IsMediaProbedPathItem(item, info, enableMediaProbe))
            {
                await SaveMediaSources(item, new List<MediaSourceInfo>()).ConfigureAwait(false);
            }
            else
            {
                await SaveMediaSources(item, info.MediaSources).ConfigureAwait(false);
            }
        }

        private static void ApplyAudioVideoFields(BaseItem item, ChannelItemInfo info)
        {
            if (item is Audio channelAudioItem)
            {
                channelAudioItem.ExtraType = info.ExtraType;

                var mediaSource = info.MediaSources.FirstOrDefault();
                item.Path = mediaSource?.Path;
            }

            if (item is Video channelVideoItem)
            {
                channelVideoItem.ExtraType = info.ExtraType;

                var mediaSource = info.MediaSources.FirstOrDefault();
                item.Path = mediaSource?.Path;
            }
        }

        private static void ApplyRunTimeTicks(BaseItem item, ChannelItemInfo info, bool isNew, bool enableMediaProbe)
        {
            if (info.IsLiveStream)
            {
                item.RunTimeTicks = null;
            }
            else if (isNew || !enableMediaProbe)
            {
                item.RunTimeTicks = info.RunTimeTicks;
            }
        }

        private List<Channel> FilterByRecordingsFolder(List<Channel> channels, ChannelQuery query)
        {
            if (query.IsRecordingsFolder.HasValue)
            {
                var val = query.IsRecordingsFolder.Value;
                channels = channels.Where(i =>
                {
                    try
                    {
                        return (GetChannelProvider(i) is IHasFolderAttributes hasAttributes
                            && hasAttributes.Attributes.Contains("Recordings", StringComparison.OrdinalIgnoreCase)) == val;
                    }
                    catch
                    {
                        return false;
                    }
                }).ToList();
            }

            return channels;
        }

        private static bool IsMediaSourceSaveNeeded(ChannelItemInfo info, ItemChangeState state)
        {
            return (state.IsNew || state.ForceUpdate) && info.Type == ChannelItemType.Media;
        }

        private static bool IsMediaProbedPathItem(BaseItem item, ChannelItemInfo info, bool enableMediaProbe)
        {
            return enableMediaProbe && !info.IsLiveStream && item.HasPathProtocol;
        }

        private static bool IsRefreshNeeded(BaseItem item, ItemChangeState state)
        {
            return state.IsNew || state.ForceUpdate || item.DateLastRefreshed == DateTime.MinValue;
        }

        private readonly record struct ChannelParent(Guid InternalChannelId, BaseItem ParentFolder);

        private readonly record struct ChannelItemLookup(BaseItem Item, bool IsNew);

        private readonly record struct ItemChangeState(bool IsNew, bool ForceUpdate);
    }
}
