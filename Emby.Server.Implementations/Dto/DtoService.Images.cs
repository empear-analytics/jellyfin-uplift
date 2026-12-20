#pragma warning disable CS1591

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
        private string[] GetImageTags(BaseItem item, List<ItemImageInfo> images)
        {
            return images
                .Select(p => GetImageCacheTag(item, p))
                .Where(i => i is not null)
                .ToArray()!; // null values got filtered out
        }

        private string? GetImageCacheTag(BaseItem item, ItemImageInfo image)
        {
            try
            {
                return _imageProcessor.GetImageCacheTag(item, image);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error getting {ImageType} image info for {Path}", image.Type, image.Path);
                return null;
            }
        }

        private string? GetTagAndFillBlurhash(BaseItemDto dto, BaseItem item, ImageType imageType, int imageIndex = 0)
        {
            var image = item.GetImageInfo(imageType, imageIndex);
            if (image is not null)
            {
                return GetTagAndFillBlurhash(dto, item, image);
            }

            return null;
        }

        private string? GetTagAndFillBlurhash(BaseItemDto dto, BaseItem item, ItemImageInfo image)
        {
            var tag = GetImageCacheTag(item, image);
            if (tag is null)
            {
                return null;
            }

            if (!string.IsNullOrEmpty(image.BlurHash))
            {
                dto.ImageBlurHashes ??= [];

                if (!dto.ImageBlurHashes.TryGetValue(image.Type, out var value))
                {
                    value = [];
                    dto.ImageBlurHashes[image.Type] = value;
                }

                value[tag] = image.BlurHash;
            }

            return tag;
        }

        private string[] GetTagsAndFillBlurhashes(BaseItemDto dto, BaseItem item, ImageType imageType, int limit)
        {
            return GetTagsAndFillBlurhashes(dto, item, imageType, item.GetImages(imageType).Take(limit).ToList());
        }

        private string[] GetTagsAndFillBlurhashes(BaseItemDto dto, BaseItem item, ImageType imageType, List<ItemImageInfo> images)
        {
            var tags = GetImageTags(item, images);
            var hashes = new Dictionary<string, string>();
            for (int i = 0; i < images.Count; i++)
            {
                var img = images[i];
                if (!string.IsNullOrEmpty(img.BlurHash))
                {
                    var tag = tags[i];
                    hashes[tag] = img.BlurHash;
                }
            }

            if (hashes.Count > 0)
            {
                dto.ImageBlurHashes ??= [];

                dto.ImageBlurHashes[imageType] = hashes;
            }

            return tags;
        }

        private BaseItem? GetImageDisplayParent(BaseItem currentItem, BaseItem originalItem, IReadOnlyDictionary<string, MusicArtist[]>? artistsBatch)
        {
            if (currentItem is MusicAlbum musicAlbum)
            {
                var artist = GetBatchedAlbumArtist(musicAlbum, artistsBatch) ?? musicAlbum.GetMusicArtist(new DtoOptions(false));
                if (artist is not null)
                {
                    return artist;
                }
            }

            var parent = currentItem.DisplayParent ?? currentItem.GetOwner() ?? currentItem.GetParent();

            if (NeedsCollectionFolderParent(parent, originalItem))
            {
                parent = _libraryManager.GetCollectionFolders(originalItem).FirstOrDefault();
            }

            return parent;
        }

        private static bool NeedsCollectionFolderParent(BaseItem? parent, BaseItem originalItem)
        {
            return parent is null && originalItem is not UserRootFolder && originalItem is not UserView && originalItem is not AggregateFolder && originalItem is not ICollectionFolder && originalItem is not Channel;
        }

        private static MusicArtist? GetBatchedAlbumArtist(MusicAlbum album, IReadOnlyDictionary<string, MusicArtist[]>? artistsBatch)
        {
            if (artistsBatch is null)
            {
                return null;
            }

            var name = album.AlbumArtists.Count > 0 ? album.AlbumArtists[0] : null;
            return !string.IsNullOrEmpty(name) && artistsBatch.TryGetValue(name, out var artists) && artists.Length > 0
                ? artists[0]
                : null;
        }

        private void AddInheritedImages(BaseItemDto dto, BaseItem item, DtoOptions options, ParentImageSources sources)
        {
            AddPlaylistsViewParentPrimaryImage(dto, item, options);

            if (!item.SupportsInheritedParentImages)
            {
                return;
            }

            var logoLimit = options.GetImageLimit(ImageType.Logo);
            var artLimit = options.GetImageLimit(ImageType.Art);
            var thumbLimit = options.GetImageLimit(ImageType.Thumb);
            var backdropLimit = options.GetImageLimit(ImageType.Backdrop);

            // For now. Emby apps are not using this
            artLimit = 0;

            if (HasNoInheritedImageLimit(logoLimit, artLimit, thumbLimit, backdropLimit))
            {
                return;
            }

            var imageTags = dto.ImageTags;

            var parentImageContext = new ParentImageContext(imageTags, logoLimit, artLimit, thumbLimit, backdropLimit);

            AddInheritedParentImages(dto, item, sources, parentImageContext);
        }

        private void AddInheritedParentImages(BaseItemDto dto, BaseItem item, ParentImageSources sources, ParentImageContext context)
        {
            BaseItem? parent = null;
            var isFirst = true;

            while (NeedsParentLogoArtOrThumb(context.ImageTags, context.LogoLimit, context.ArtLimit, context.ThumbLimit)
                || parent is Series)
            {
                parent ??= isFirst ? GetImageDisplayParent(item, item, sources.ArtistsBatch) ?? sources.Owner : parent;
                if (parent is null)
                {
                    break;
                }

                var allImages = parent.ImageInfos;

                AddParentLogoArtAndThumbImages(dto, parent, allImages, context);

                AddParentBackdropImages(dto, parent, allImages, context.BackdropLimit);

                isFirst = false;

                if (!parent.SupportsInheritedParentImages)
                {
                    break;
                }

                parent = GetImageDisplayParent(parent, item, sources.ArtistsBatch);
            }
        }

        private void AddParentLogoArtAndThumbImages(BaseItemDto dto, BaseItem parent, ItemImageInfo[] allImages, ParentImageContext context)
        {
            if (NeedsParentLogo(context.ImageTags, context.LogoLimit, dto) && allImages.FirstOrDefault(i => i.Type == ImageType.Logo) is { } logoImage)
            {
                dto.ParentLogoItemId = parent.Id;
                dto.ParentLogoImageTag = GetTagAndFillBlurhash(dto, parent, logoImage);
            }

            if (NeedsParentArt(context.ImageTags, context.ArtLimit, dto) && allImages.FirstOrDefault(i => i.Type == ImageType.Art) is { } artImage)
            {
                dto.ParentArtItemId = parent.Id;
                dto.ParentArtImageTag = GetTagAndFillBlurhash(dto, parent, artImage);
            }

            if (NeedsParentThumb(context.ImageTags, context.ThumbLimit, dto, parent) && allImages.FirstOrDefault(i => i.Type == ImageType.Thumb) is { } thumbImage)
            {
                dto.ParentThumbItemId = parent.Id;
                dto.ParentThumbImageTag = GetTagAndFillBlurhash(dto, parent, thumbImage);
            }
        }

        private static bool HasNoInheritedImageLimit(int logoLimit, int artLimit, int thumbLimit, int backdropLimit)
        {
            return logoLimit == 0 && artLimit == 0 && thumbLimit == 0 && backdropLimit == 0;
        }

        private static bool NeedsParentLogoArtOrThumb(Dictionary<ImageType, string>? imageTags, int logoLimit, int artLimit, int thumbLimit)
        {
            return NeedsParentLogoOrArt(imageTags, logoLimit, artLimit)
                || (!(imageTags is not null && imageTags.ContainsKey(ImageType.Thumb)) && thumbLimit > 0);
        }

        private static bool NeedsParentLogoOrArt(Dictionary<ImageType, string>? imageTags, int logoLimit, int artLimit)
        {
            return (!(imageTags is not null && imageTags.ContainsKey(ImageType.Logo)) && logoLimit > 0)
                || (!(imageTags is not null && imageTags.ContainsKey(ImageType.Art)) && artLimit > 0);
        }

        private static bool NeedsParentLogo(Dictionary<ImageType, string>? imageTags, int logoLimit, BaseItemDto dto)
        {
            return logoLimit > 0 && !(imageTags is not null && imageTags.ContainsKey(ImageType.Logo)) && dto.ParentLogoItemId is null;
        }

        private static bool NeedsParentArt(Dictionary<ImageType, string>? imageTags, int artLimit, BaseItemDto dto)
        {
            return artLimit > 0 && !(imageTags is not null && imageTags.ContainsKey(ImageType.Art)) && dto.ParentArtItemId is null;
        }

        private static bool NeedsParentThumb(Dictionary<ImageType, string>? imageTags, int thumbLimit, BaseItemDto dto, BaseItem parent)
        {
            return thumbLimit > 0 && !(imageTags is not null && imageTags.ContainsKey(ImageType.Thumb)) && (dto.ParentThumbItemId is null || parent is Series) && parent is not ICollectionFolder && parent is not UserView;
        }

        private void AddParentBackdropImages(BaseItemDto dto, BaseItem parent, ItemImageInfo[] allImages, int backdropLimit)
        {
            if (backdropLimit > 0 && !HasAnyBackdropImageTags(dto))
            {
                var images = allImages.Where(i => i.Type == ImageType.Backdrop).Take(backdropLimit).ToList();

                if (images.Count > 0)
                {
                    dto.ParentBackdropItemId = parent.Id;
                    dto.ParentBackdropImageTags = GetTagsAndFillBlurhashes(dto, parent, ImageType.Backdrop, images);
                }
            }
        }

        private static bool HasAnyBackdropImageTags(BaseItemDto dto)
        {
            return (dto.BackdropImageTags is not null && dto.BackdropImageTags.Length > 0) || (dto.ParentBackdropImageTags is not null && dto.ParentBackdropImageTags.Length > 0);
        }

        private void AddPlaylistsViewParentPrimaryImage(BaseItemDto dto, BaseItem item, DtoOptions options)
        {
            if (item is not UserView { ViewType: CollectionType.playlists } playlistsView)
            {
                return;
            }

            if (options.GetImageLimit(ImageType.Primary) <= 0)
            {
                return;
            }

            if (playlistsView.DisplayParentId.IsEmpty())
            {
                return;
            }

            var displayParent = _libraryManager.GetItemById(playlistsView.DisplayParentId);
            var displayParentPrimaryImage = displayParent?.GetImageInfo(ImageType.Primary, 0);

            if (displayParentPrimaryImage is null)
            {
                return;
            }

            dto.ImageTags?.Remove(ImageType.Primary);
            dto.ParentPrimaryImageItemId = displayParent!.Id;
            dto.ParentPrimaryImageTag = GetTagAndFillBlurhash(dto, displayParent, displayParentPrimaryImage);
        }

        /// <summary>
        /// Attaches the primary image aspect ratio.
        /// </summary>
        /// <param name="dto">The dto.</param>
        /// <param name="item">The item.</param>
        public void AttachPrimaryImageAspectRatio(IItemDto dto, BaseItem item)
        {
            dto.PrimaryImageAspectRatio = GetPrimaryImageAspectRatio(item);
        }

        public double? GetPrimaryImageAspectRatio(BaseItem item)
        {
            var imageInfo = item.GetImageInfo(ImageType.Primary, 0);

            if (imageInfo is null)
            {
                return null;
            }

            if (!imageInfo.IsLocalFile)
            {
                return item.GetDefaultPrimaryImageAspectRatio();
            }

            try
            {
                var size = _imageProcessor.GetImageDimensions(item, imageInfo);
                var width = size.Width;
                var height = size.Height;
                if (width > 0 && height > 0)
                {
                    return (double)width / height;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to determine primary image aspect ratio for {ImagePath}", imageInfo.Path);
            }

            return item.GetDefaultPrimaryImageAspectRatio();
        }

        private readonly record struct ParentImageSources(BaseItem? Owner, IReadOnlyDictionary<string, MusicArtist[]>? ArtistsBatch);

        private readonly record struct ParentImageContext(Dictionary<ImageType, string>? ImageTags, int LogoLimit, int ArtLimit, int ThumbLimit, int BackdropLimit);
    }
}
