using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Jellyfin.Data;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Extensions;
using MediaBrowser.Common;
using MediaBrowser.Controller.Channels;
using MediaBrowser.Controller.Chapters;
using MediaBrowser.Controller.Drawing;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Controller.Playlists;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Trickplay;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Querying;
using Microsoft.Extensions.Logging;
using Book = MediaBrowser.Controller.Entities.Book;
using Episode = MediaBrowser.Controller.Entities.TV.Episode;
using Movie = MediaBrowser.Controller.Entities.Movies.Movie;
using MusicAlbum = MediaBrowser.Controller.Entities.Audio.MusicAlbum;
using Person = MediaBrowser.Controller.Entities.Person;
using Photo = MediaBrowser.Controller.Entities.Photo;
using Season = MediaBrowser.Controller.Entities.TV.Season;
using Series = MediaBrowser.Controller.Entities.TV.Series;

namespace Emby.Server.Implementations.Dto
{
    public partial class DtoService
    {
        private static void SetBookProperties(BaseItemDto dto, Book item)
        {
            dto.SeriesName = item.SeriesName;
        }

        private static void SetPhotoProperties(BaseItemDto dto, Photo item)
        {
            dto.CameraMake = item.CameraMake;
            dto.CameraModel = item.CameraModel;
            dto.Software = item.Software;
            dto.ExposureTime = item.ExposureTime;
            dto.FocalLength = item.FocalLength;
            dto.ImageOrientation = item.Orientation;
            dto.Aperture = item.Aperture;
            dto.ShutterSpeed = item.ShutterSpeed;

            dto.Latitude = item.Latitude;
            dto.Longitude = item.Longitude;
            dto.Altitude = item.Altitude;
            dto.IsoSpeedRating = item.IsoSpeedRating;

            var album = item.AlbumEntity;

            if (album is not null)
            {
                dto.Album = album.Name;
                dto.AlbumId = album.Id;
            }
        }

        private void SetMusicVideoProperties(BaseItemDto dto, MusicVideo item)
        {
            if (!string.IsNullOrEmpty(item.Album))
            {
                var parentAlbumIds = _libraryManager.GetItemIds(new InternalItemsQuery
                {
                    IncludeItemTypes = new[] { BaseItemKind.MusicAlbum },
                    Name = item.Album,
                    Limit = 1
                });

                if (parentAlbumIds.Count > 0)
                {
                    dto.AlbumId = parentAlbumIds[0];
                }
            }

            dto.Album = item.Album;
        }

        /// <summary>
        /// Sets simple property values on a DTOBaseItem.
        /// </summary>
        /// <param name="target">The dto, the item, the owner and the options.</param>
        /// <param name="artistsBatch">Optional pre-fetched artist lookup shared across a batch of items.</param>
        /// <param name="user">The user, for per-user values such as the accessible media source count.</param>
        /// <param name="alternateVersionItemIds">Optional pre-fetched set of item IDs that own alternate versions, shared across a batch of items.</param>
        private void AttachBasicFields(BasicFieldsTarget target, IReadOnlyDictionary<string, MusicArtist[]>? artistsBatch = null, User? user = null, IReadOnlySet<Guid>? alternateVersionItemIds = null)
        {
            AttachSettingsAndTagFields(target.Dto, target.Item, target.Options);

            AttachImageFields(target.Dto, target.Item, target.Options);

            AttachIdentityFields(target.Dto, target.Item, target.Options);

            AttachTitleFields(target.Dto, target.Item, target.Options);

            AddInheritedImages(target.Dto, target.Item, target.Options, new ParentImageSources(target.Owner, artistsBatch));

            AttachPathAndSortFields(target.Dto, target.Item, target.Owner, target.Options);

            AttachTaglines(target.Dto, target.Item, target.Options);

            AttachTypeAndRatingFields(target.Dto, target.Item);

            // Add audio info
            AttachAudioInfo(target.Dto, target.Item);

            AttachArtistItems(target.Dto, target.Item, artistsBatch);

            AttachAlbumArtistItems(target.Dto, target.Item, artistsBatch);

            // Add video info
            var videoFieldsContext = new VideoFieldsContext(target.Dto, target.Options, user, alternateVersionItemIds);
            AttachVideoInfo(videoFieldsContext, target.Item);

            if (target.Options.ContainsField(ItemFields.Chapters))
            {
                target.Dto.Chapters = _chapterManager.GetChapters(target.Item.Id).ToList();
            }

            AttachMediaStreams(target.Dto, target.Item, target.Options);

            AttachExtraCounts(target.Dto, target.Item, target.Options);

            // Add EpisodeInfo
            AttachEpisodeInfo(target.Dto, target.Item, target.Options);

            // Add SeriesInfo
            AttachSeriesAndSeasonInfo(target.Dto, target.Item, target.Options);

            if (target.Item is MusicVideo musicVideo)
            {
                SetMusicVideoProperties(target.Dto, musicVideo);
            }

            if (target.Item is Book book)
            {
                SetBookProperties(target.Dto, book);
            }

            AttachProductionLocations(target.Dto, target.Item, target.Options);

            AttachSize(target.Dto, target.Item, target.Options);

            AttachIsHD(target.Dto, target.Item, target.Options);

            AttachPhotoAndChannelFields(target.Dto, target.Item);
        }

        private void AttachSettingsAndTagFields(BaseItemDto dto, BaseItem item, DtoOptions options)
        {
            if (options.ContainsField(ItemFields.DateCreated))
            {
                dto.DateCreated = item.DateCreated;
            }

            if (options.ContainsField(ItemFields.Settings))
            {
                dto.LockedFields = item.LockedFields;
                dto.LockData = item.IsLocked;
                dto.ForcedSortName = item.ForcedSortName;
            }

            dto.Container = item.Container;
            dto.EndDate = item.EndDate;

            if (options.ContainsField(ItemFields.ExternalUrls))
            {
                dto.ExternalUrls = _providerManager.GetExternalUrls(item).ToArray();
            }

            if (options.ContainsField(ItemFields.Tags))
            {
                dto.Tags = item.Tags;
            }

            if (item is IHasAspectRatio hasAspectRatio)
            {
                dto.AspectRatio = hasAspectRatio.AspectRatio;
            }
        }

        private void AttachImageFields(BaseItemDto dto, BaseItem item, DtoOptions options)
        {
            dto.ImageBlurHashes = [];

            var backdropLimit = options.GetImageLimit(ImageType.Backdrop);
            if (backdropLimit > 0)
            {
                dto.BackdropImageTags = GetTagsAndFillBlurhashes(dto, item, ImageType.Backdrop, backdropLimit);
            }

            if (options.ContainsField(ItemFields.Genres))
            {
                dto.Genres = item.Genres;
                AttachGenreItems(dto, item);
            }

            AttachImageTags(dto, item, options);
        }

        private static void AttachIdentityFields(BaseItemDto dto, BaseItem item, DtoOptions options)
        {
            dto.Id = item.Id;
            dto.IndexNumber = item.IndexNumber;
            dto.ParentIndexNumber = item.ParentIndexNumber;

            if (item.IsFolder)
            {
                dto.IsFolder = true;
            }
            else if (item is IHasMediaSources)
            {
                dto.IsFolder = false;
            }

            dto.MediaType = item.MediaType;

            if (item is not LiveTvProgram)
            {
                dto.LocationType = item.LocationType;
            }

            dto.Audio = item.Audio;

            if (options.ContainsField(ItemFields.Settings))
            {
                dto.PreferredMetadataCountryCode = item.PreferredMetadataCountryCode;
                dto.PreferredMetadataLanguage = item.PreferredMetadataLanguage;
            }

            dto.CriticRating = item.CriticRating;

            if (item is IHasDisplayOrder hasDisplayOrder)
            {
                dto.DisplayOrder = hasDisplayOrder.DisplayOrder;
            }

            if (item is IHasCollectionType hasCollectionType)
            {
                dto.CollectionType = hasCollectionType.CollectionType;
            }
        }

        private static void AttachTitleFields(BaseItemDto dto, BaseItem item, DtoOptions options)
        {
            if (options.ContainsField(ItemFields.RemoteTrailers))
            {
                dto.RemoteTrailers = item.RemoteTrailers;
            }

            dto.Name = item.Name;
            dto.OfficialRating = item.OfficialRating;

            if (options.ContainsField(ItemFields.Overview))
            {
                dto.Overview = item.Overview;
            }

            if (options.ContainsField(ItemFields.OriginalTitle))
            {
                dto.OriginalTitle = item.OriginalTitle;
            }

            dto.OriginalLanguage = item.OriginalLanguage;

            if (options.ContainsField(ItemFields.ParentId))
            {
                dto.ParentId = item.DisplayParentId;
            }
        }

        private void AttachPathAndSortFields(BaseItemDto dto, BaseItem item, BaseItem? owner, DtoOptions options)
        {
            if (options.ContainsField(ItemFields.Path))
            {
                dto.Path = GetMappedPath(item, owner);
            }

            if (options.ContainsField(ItemFields.EnableMediaSourceDisplay))
            {
                dto.EnableMediaSourceDisplay = item.EnableMediaSourceDisplay;
            }

            dto.PremiereDate = item.PremiereDate;
            dto.ProductionYear = item.ProductionYear;

            if (options.ContainsField(ItemFields.ProviderIds))
            {
                dto.ProviderIds = item.ProviderIds;
            }

            dto.RunTimeTicks = item.RunTimeTicks;

            if (options.ContainsField(ItemFields.SortName))
            {
                dto.SortName = item.SortName;
            }

            if (options.ContainsField(ItemFields.CustomRating))
            {
                dto.CustomRating = item.CustomRating;
            }
        }

        private static void AttachTaglines(BaseItemDto dto, BaseItem item, DtoOptions options)
        {
            if (options.ContainsField(ItemFields.Taglines))
            {
                if (!string.IsNullOrEmpty(item.Tagline))
                {
                    dto.Taglines = new string[] { item.Tagline };
                }

                dto.Taglines ??= Array.Empty<string>();
            }
        }

        private static void AttachTypeAndRatingFields(BaseItemDto dto, BaseItem item)
        {
            dto.Type = item.GetBaseItemKind();
            if ((item.CommunityRating ?? 0) > 0)
            {
                dto.CommunityRating = item.CommunityRating;
            }

            if (item is ISupportsPlaceHolders supportsPlaceHolders && supportsPlaceHolders.IsPlaceHolder)
            {
                dto.IsPlaceHolder = supportsPlaceHolders.IsPlaceHolder;
            }

            if (item.LUFS.HasValue)
            {
                // -18 LUFS reference, same as ReplayGain 2.0, compatible with ReplayGain 1.0
                dto.NormalizationGain = -18f - item.LUFS;
            }
            else if (item.NormalizationGain.HasValue)
            {
                dto.NormalizationGain = item.NormalizationGain;
            }
        }

        private static void AttachProductionLocations(BaseItemDto dto, BaseItem item, DtoOptions options)
        {
            if (options.ContainsField(ItemFields.ProductionLocations))
            {
                if (item.ProductionLocations.Length > 0 || item is Movie)
                {
                    dto.ProductionLocations = item.ProductionLocations;
                }
            }
        }

        private static void AttachSize(BaseItemDto dto, BaseItem item, DtoOptions options)
        {
            if (options.ContainsField(ItemFields.Width))
            {
                var width = item.Width;
                if (width > 0)
                {
                    dto.Width = width;
                }
            }

            if (options.ContainsField(ItemFields.Height))
            {
                var height = item.Height;
                if (height > 0)
                {
                    dto.Height = height;
                }
            }
        }

        private static void AttachIsHD(BaseItemDto dto, BaseItem item, DtoOptions options)
        {
            if (options.ContainsField(ItemFields.IsHD))
            {
                // Compatibility
                if (item.IsHD)
                {
                    dto.IsHD = true;
                }
            }
        }

        private void AttachPhotoAndChannelFields(BaseItemDto dto, BaseItem item)
        {
            if (item is Photo photo)
            {
                SetPhotoProperties(dto, photo);
            }

            dto.ChannelId = item.ChannelId;

            if (item.SourceType == SourceType.Channel)
            {
                var channel = _libraryManager.GetItemById(item.ChannelId);
                if (channel is not null)
                {
                    dto.ChannelName = channel.Name;
                }
            }
        }

        private void AttachImageTags(BaseItemDto dto, BaseItem item, DtoOptions options)
        {
            if (!options.EnableImages)
            {
                return;
            }

            dto.ImageTags = [];

            // Prevent implicitly captured closure
            var currentItem = item;
            foreach (var image in currentItem.ImageInfos.Where(i => !currentItem.AllowsMultipleImages(i.Type)))
            {
                if (options.GetImageLimit(image.Type) > 0)
                {
                    var tag = GetTagAndFillBlurhash(dto, item, image);

                    if (tag is not null)
                    {
                        dto.ImageTags[image.Type] = tag;
                    }
                }
            }
        }

        private void AttachAudioInfo(BaseItemDto dto, BaseItem item)
        {
            if (item is Audio audio)
            {
                dto.Album = audio.Album;
                dto.ExtraType = audio.ExtraType;

                var albumParent = audio.AlbumEntity;

                if (albumParent is not null)
                {
                    dto.AlbumId = albumParent.Id;
                    dto.AlbumPrimaryImageTag = GetTagAndFillBlurhash(dto, albumParent, ImageType.Primary);
                    if (albumParent.LUFS.HasValue)
                    {
                        // -18 LUFS reference, same as ReplayGain 2.0, compatible with ReplayGain 1.0
                        dto.AlbumNormalizationGain = -18f - albumParent.LUFS;
                    }
                    else if (albumParent.NormalizationGain.HasValue)
                    {
                        dto.AlbumNormalizationGain = albumParent.NormalizationGain;
                    }
                }

                // if (options.ContainsField(ItemFields.MediaSourceCount))
                // {
                // Songs always have one
                // }
            }
        }

        private void AttachArtistItems(BaseItemDto dto, BaseItem item, IReadOnlyDictionary<string, MusicArtist[]>? artistsBatch)
        {
            if (item is IHasArtist hasArtist)
            {
                dto.Artists = hasArtist.Artists;

                // var artistItems = _libraryManager.GetArtists(new InternalItemsQuery
                // {
                //    EnableTotalRecordCount = false,
                //    ItemIds = new[] { item.Id.ToString("N", CultureInfo.InvariantCulture) }
                // });

                // dto.ArtistItems = artistItems.Items
                //    .Select(i =>
                //    {
                //        var artist = i.Item1;
                //        return new NameIdPair
                //        {
                //            Name = artist.Name,
                //            Id = artist.Id.ToString("N", CultureInfo.InvariantCulture)
                //        };
                //    })
                //    .ToList();

                // Include artists that are not in the database yet, e.g., just added via metadata editor
                // var foundArtists = artistItems.Items.Select(i => i.Item1.Name).ToList();
                var artistsLookup = artistsBatch
                    ?? _libraryManager.GetArtists([.. hasArtist.Artists.Where(e => !string.IsNullOrWhiteSpace(e))]);

                dto.ArtistItems = hasArtist.Artists
                    .Where(name => !string.IsNullOrWhiteSpace(name))
                    .Distinct()
                    .Select(name => artistsLookup.TryGetValue(name, out var artists) && artists.Length > 0
                        ? new NameGuidPair { Name = name, Id = artists[0].Id }
                        : null)
                    .Where(item => item is not null)
                    .ToArray();
            }
        }

        private void AttachAlbumArtistItems(BaseItemDto dto, BaseItem item, IReadOnlyDictionary<string, MusicArtist[]>? artistsBatch)
        {
            if (item is IHasAlbumArtist hasAlbumArtist)
            {
                dto.AlbumArtist = hasAlbumArtist.AlbumArtists.FirstOrDefault();

                // var artistItems = _libraryManager.GetAlbumArtists(new InternalItemsQuery
                // {
                //    EnableTotalRecordCount = false,
                //    ItemIds = new[] { item.Id.ToString("N", CultureInfo.InvariantCulture) }
                // });

                // dto.AlbumArtists = artistItems.Items
                //    .Select(i =>
                //    {
                //        var artist = i.Item1;
                //        return new NameIdPair
                //        {
                //            Name = artist.Name,
                //            Id = artist.Id.ToString("N", CultureInfo.InvariantCulture)
                //        };
                //    })
                //    .ToList();

                var albumArtistsLookup = artistsBatch
                    ?? _libraryManager.GetArtists([.. hasAlbumArtist.AlbumArtists.Where(e => !string.IsNullOrWhiteSpace(e))]);

                dto.AlbumArtists = hasAlbumArtist.AlbumArtists
                    .Where(name => !string.IsNullOrWhiteSpace(name))
                    .Distinct()
                    .Select(name => albumArtistsLookup.TryGetValue(name, out var albumArtists) && albumArtists.Length > 0
                        ? new NameGuidPair { Name = name, Id = albumArtists[0].Id }
                        : null)
                    .Where(item => item is not null)
                    .ToArray();
            }
        }

        private void AttachVideoInfo(VideoFieldsContext context, BaseItem item)
        {
            if (item is Video video)
            {
                context.Dto.VideoType = video.VideoType;
                context.Dto.Video3DFormat = video.Video3DFormat;
                context.Dto.IsoType = video.IsoType;

                if (video.HasSubtitles)
                {
                    context.Dto.HasSubtitles = video.HasSubtitles;
                }

                if (video.AdditionalParts.Length != 0)
                {
                    context.Dto.PartCount = video.AdditionalParts.Length + 1;
                }

                AttachMediaSourceCount(context, video);

                AttachTrickplay(context.Dto, item, context.Options);

                context.Dto.ExtraType = video.ExtraType;
            }
        }

        private static void AttachMediaSourceCount(VideoFieldsContext context, Video video)
        {
            if (context.Options.ContainsField(ItemFields.MediaSourceCount))
            {
                // A video with no primary version and no alternate versions always has a single
                // media source. Only compute the count for videos that might have more: a primary
                // version, or membership in the batch's set of items that own alternate versions.
                // Without the batch we can't rule it out, so fall back to computing (the single-item
                // path). Everything else is the common case and keeps the default count of one.
                if (MayHaveAlternateVersions(context, video))
                {
                    // Match the per-user filtering of the media sources: versions the user cannot
                    // access are not selectable, so they must not count towards the badge either.
                    var mediaSourceCount = HasNoUserVisibleVersionFilter(context, video)
                        ? video.MediaSourceCount
                            : video.GetAllVersions().Count(v => v.Id.Equals(video.Id) || v.IsVisibleStandalone(context.User));
                    if (mediaSourceCount != 1)
                    {
                        context.Dto.MediaSourceCount = mediaSourceCount;
                    }
                }
            }
        }

        private static bool MayHaveAlternateVersions(VideoFieldsContext context, Video video)
        {
            return context.AlternateVersionItemIds is null
                || video.PrimaryVersionId.HasValue
                || context.AlternateVersionItemIds.Contains(video.Id);
        }

        private static bool HasNoUserVisibleVersionFilter(VideoFieldsContext context, Video video)
        {
            return context.User is null
                || (!video.PrimaryVersionId.HasValue && video.LinkedAlternateVersions.Length == 0 && !video.HasLocalAlternateVersions);
        }

        private void AttachTrickplay(BaseItemDto dto, BaseItem item, DtoOptions options)
        {
            if (options.ContainsField(ItemFields.Trickplay))
            {
                var trickplay = _trickplayManager.GetTrickplayManifest(item).GetAwaiter().GetResult();
                dto.Trickplay = trickplay.ToDictionary(
                    mediaStream => mediaStream.Key,
                    mediaStream => mediaStream.Value.ToDictionary(
                        width => width.Key,
                        width => new TrickplayInfoDto(width.Value)));
            }
        }

        private void AttachMediaStreams(BaseItemDto dto, BaseItem item, DtoOptions options)
        {
            if (!options.ContainsField(ItemFields.MediaStreams))
            {
                return;
            }

            // Add VideoInfo
            if (item is not IHasMediaSources)
            {
                return;
            }

            MediaStream[] mediaStreams;

            if (dto.MediaSources is not null && dto.MediaSources.Length > 0)
            {
                if (item.SourceType == SourceType.Channel)
                {
                    mediaStreams = dto.MediaSources[0].MediaStreams.ToArray();
                }
                else
                {
                    string id = item.Id.ToString("N", CultureInfo.InvariantCulture);
                    mediaStreams = dto.MediaSources.Where(i => string.Equals(i.Id, id, StringComparison.OrdinalIgnoreCase))
                        .SelectMany(i => i.MediaStreams)
                        .ToArray();
                }
            }
            else
            {
                mediaStreams = _mediaSourceManager.GetStaticMediaSources(item, true)[0].MediaStreams.ToArray();
            }

            dto.MediaStreams = mediaStreams;
        }

        private static void AttachExtraCounts(BaseItemDto dto, BaseItem item, DtoOptions options)
        {
            BaseItem[]? allExtras = null;

            if (options.ContainsField(ItemFields.SpecialFeatureCount))
            {
                allExtras = item.GetExtras().ToArray();
                dto.SpecialFeatureCount = allExtras.Count(i => i.ExtraType.HasValue && BaseItem.DisplayExtraTypes.Contains(i.ExtraType.Value));
            }

            if (options.ContainsField(ItemFields.LocalTrailerCount))
            {
                if (item is IHasTrailers hasTrailers)
                {
                    dto.LocalTrailerCount = hasTrailers.LocalTrailers.Count;
                }
                else
                {
                    dto.LocalTrailerCount = (allExtras ?? item.GetExtras()).Count(i => i.ExtraType == ExtraType.Trailer);
                }
            }
        }

        private void AttachEpisodeInfo(BaseItemDto dto, BaseItem item, DtoOptions options)
        {
            if (item is not Episode episode)
            {
                return;
            }

            dto.IndexNumberEnd = episode.IndexNumberEnd;
            dto.SeriesName = episode.SeriesName;

            if (options.ContainsField(ItemFields.SpecialEpisodeNumbers))
            {
                dto.AirsAfterSeasonNumber = episode.AirsAfterSeasonNumber;
                dto.AirsBeforeEpisodeNumber = episode.AirsBeforeEpisodeNumber;
                dto.AirsBeforeSeasonNumber = episode.AirsBeforeSeasonNumber;
            }

            dto.SeasonName = episode.SeasonName;
            dto.SeasonId = episode.SeasonId;
            dto.SeriesId = episode.SeriesId;

            Series? episodeSeries = null;

            // this block will add the series poster for episodes without a poster
            // TODO maybe remove the if statement entirely
            // if (options.ContainsField(ItemFields.SeriesPrimaryImage))
            {
                episodeSeries ??= episode.Series;
                AttachSeriesPrimaryImage(dto, episodeSeries);
            }

            AttachEpisodeParentPrimaryImage(dto, episode, episodeSeries, options);

            if (options.ContainsField(ItemFields.SeriesStudio))
            {
                episodeSeries ??= episode.Series;
                if (episodeSeries is not null)
                {
                    dto.SeriesStudio = episodeSeries.Studios.FirstOrDefault();
                }
            }
        }

        private void AttachEpisodeParentPrimaryImage(BaseItemDto dto, Episode episode, Series? episodeSeries, DtoOptions options)
        {
            if (options.GetImageLimit(ImageType.Primary) > 0)
            {
                var episodeSeason = episode.Season;
                var seasonPrimaryTag = episodeSeason is not null
                    ? GetTagAndFillBlurhash(dto, episodeSeason, ImageType.Primary)
                    : null;

                if (seasonPrimaryTag is not null)
                {
                    dto.ParentPrimaryImageItemId = episodeSeason!.Id;
                    dto.ParentPrimaryImageTag = seasonPrimaryTag;
                }
                else if (episodeSeries is not null && dto.SeriesPrimaryImageTag is not null)
                {
                    dto.ParentPrimaryImageItemId = episodeSeries.Id;
                    dto.ParentPrimaryImageTag = dto.SeriesPrimaryImageTag;
                }
            }
        }

        private void AttachSeriesAndSeasonInfo(BaseItemDto dto, BaseItem item, DtoOptions options)
        {
            Series? series;
            if (item is Series tmp)
            {
                series = tmp;
                dto.AirDays = series.AirDays;
                dto.AirTime = series.AirTime;
                dto.Status = series.Status?.ToString();
            }

            // Add SeasonInfo
            if (item is Season season)
            {
                dto.SeriesName = season.SeriesName;
                dto.SeriesId = season.SeriesId;

                series = null;

                if (options.ContainsField(ItemFields.SeriesStudio))
                {
                    series ??= season.Series;
                    if (series is not null)
                    {
                        dto.SeriesStudio = series.Studios.FirstOrDefault();
                    }
                }

                // this block will add the series poster for seasons without a poster
                // TODO maybe remove the if statement entirely
                // if (options.ContainsField(ItemFields.SeriesPrimaryImage))
                {
                    series ??= season.Series;
                    AttachSeriesPrimaryImage(dto, series);
                }
            }
        }

        private void AttachSeriesPrimaryImage(BaseItemDto dto, Series? series)
        {
            if (series is not null)
            {
                dto.SeriesPrimaryImageTag = GetTagAndFillBlurhash(dto, series, ImageType.Primary);
                if (dto.ImageTags is null || !dto.ImageTags.ContainsKey(ImageType.Primary))
                {
                    AttachPrimaryImageAspectRatio(dto, series);
                }
            }
        }

        private readonly record struct BasicFieldsTarget(BaseItemDto Dto, BaseItem Item, BaseItem? Owner, DtoOptions Options);

        private readonly record struct VideoFieldsContext(BaseItemDto Dto, DtoOptions Options, User? User, IReadOnlySet<Guid>? AlternateVersionItemIds);
    }
}
