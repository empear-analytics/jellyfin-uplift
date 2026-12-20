using System;
using System.Linq;
using System.Xml;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace MediaBrowser.XbmcMetadata.Parsers
{
    public partial class BaseNfoParser<T>
        where T : BaseItem
    {
        private void FetchThumbNode(XmlReader reader, MetadataResult<T> itemResult, string parentNode)
        {
            var artType = reader.GetAttribute("aspect");
            var val = reader.ReadElementContentAsString();

            // artType is null if the thumb node is a child of the fanart tag
            // -> set image type to fanart
            if (string.IsNullOrWhiteSpace(artType) && parentNode.Equals("fanart", StringComparison.Ordinal))
            {
                artType = "fanart";
            }
            else if (string.IsNullOrWhiteSpace(artType))
            {
                // Sonarr writes thumb tags for posters without aspect property
                artType = "poster";
            }

            // skip:
            // - empty uri
            // - tag containing '.' because we can't set images for seasons, episodes or movie sets within series or movies
            if (string.IsNullOrEmpty(val) || artType.Contains('.', StringComparison.Ordinal))
            {
                return;
            }

            ImageType imageType = GetImageType(artType);

            if (!Uri.TryCreate(val, UriKind.Absolute, out var uri))
            {
                Logger.LogError("Image location {Path} specified in nfo file for {ItemName} is not a valid URL or file path.", val, itemResult.Item.Name);
                return;
            }

            AddImageFromNfo(itemResult, val, uri, imageType);
        }

        private void AddImageFromNfo(MetadataResult<T> itemResult, string val, Uri uri, ImageType imageType)
        {
            if (uri.IsFile)
            {
                AddLocalImageFromNfo(itemResult, val, uri, imageType);
            }
            else
            {
                AddRemoteImageFromNfo(itemResult, uri, imageType);
            }
        }

        private void AddLocalImageFromNfo(MetadataResult<T> itemResult, string val, Uri uri, ImageType imageType)
        {
            // only allow one item of each type
            if (itemResult.Images.Any(x => x.Type == imageType))
            {
                return;
            }

            var fileSystemMetadata = _directoryService.GetFile(val);
            // nonexistent file returns null
            if (fileSystemMetadata is null || !fileSystemMetadata.Exists)
            {
                Logger.LogWarning("Artwork file {Path} specified in nfo file for {ItemName} does not exist.", uri, itemResult.Item.Name);
                return;
            }

            itemResult.Images.Add(new LocalImageInfo()
            {
                FileInfo = fileSystemMetadata,
                Type = imageType
            });
        }

        private static void AddRemoteImageFromNfo(MetadataResult<T> itemResult, Uri uri, ImageType imageType)
        {
            // only allow one item of each type
            if (itemResult.RemoteImages.Any(x => x.Type == imageType))
            {
                return;
            }

            itemResult.RemoteImages.Add((uri.ToString(), imageType));
        }

        /// <summary>
        /// Parses the <see cref="ImageType"/> from the NFO aspect property.
        /// </summary>
        /// <param name="aspect">The NFO aspect property.</param>
        /// <returns>The <see cref="ImageType"/>.</returns>
        private static ImageType GetImageType(string aspect)
        {
            return aspect switch
            {
                "banner" => ImageType.Banner,
                "clearlogo" => ImageType.Logo,
                "discart" => ImageType.Disc,
                _ => GetArtworkImageType(aspect),
            };
        }

        private static ImageType GetArtworkImageType(string aspect)
        {
            return aspect switch
            {
                "landscape" => ImageType.Thumb,
                "clearart" => ImageType.Art,
                "fanart" => ImageType.Backdrop,
                // unknown type (including "poster") --> primary
                _ => ImageType.Primary,
            };
        }
    }
}
