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

        private readonly record struct ParentImageSources(BaseItem? Owner, IReadOnlyDictionary<string, MusicArtist[]>? ArtistsBatch);

        private readonly record struct ParentImageContext(Dictionary<ImageType, string>? ImageTags, int LogoLimit, int ArtLimit, int ThumbLimit, int BackdropLimit);
    }
}
