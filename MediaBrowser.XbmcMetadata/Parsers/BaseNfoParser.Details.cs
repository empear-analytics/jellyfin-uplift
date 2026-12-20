using System;
using System.Globalization;
using System.Linq;
using System.Xml;
using Jellyfin.Data.Enums;
using Jellyfin.Extensions;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Extensions;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using MediaBrowser.XbmcMetadata.Configuration;
using MediaBrowser.XbmcMetadata.Savers;
using Microsoft.Extensions.Logging;

namespace MediaBrowser.XbmcMetadata.Parsers
{
    public partial class BaseNfoParser<T>
        where T : BaseItem
    {
        private void FetchTrailerDataFromXmlNode(XmlReader reader, MetadataResult<T> itemResult, T item, XbmcMetadataOptions nfoConfiguration)
        {
            switch (reader.Name)
            {
                case "trailer":
                    var trailer = reader.ReadNormalizedString();
                    if (!string.IsNullOrEmpty(trailer))
                    {
                        if (trailer.StartsWith("plugin://plugin.video.youtube/?action=play_video&videoid=", StringComparison.OrdinalIgnoreCase))
                        {
                            // Deprecated format
                            item.AddTrailerUrl(trailer.Replace(
                                "plugin://plugin.video.youtube/?action=play_video&videoid=",
                                BaseNfoSaver.YouTubeWatchUrl,
                                StringComparison.OrdinalIgnoreCase));

                            var suggestedUrl = trailer.Replace(
                                "plugin://plugin.video.youtube/?action=play_video&videoid=",
                                "plugin://plugin.video.youtube/play/?video_id=",
                                StringComparison.OrdinalIgnoreCase);
                            Logger.LogWarning("Trailer URL uses a deprecated format : {Url}. Using {NewUrl} instead is advised.", trailer, suggestedUrl);
                        }
                        else if (trailer.StartsWith("plugin://plugin.video.youtube/play/?video_id=", StringComparison.OrdinalIgnoreCase))
                        {
                            // Proper format
                            item.AddTrailerUrl(trailer.Replace(
                                "plugin://plugin.video.youtube/play/?video_id=",
                                BaseNfoSaver.YouTubeWatchUrl,
                                StringComparison.OrdinalIgnoreCase));
                        }
                    }

                    break;
                default:
                    FetchDisplayOrderDataFromXmlNode(reader, itemResult, item, nfoConfiguration);
                    break;
            }
        }

        private void FetchDisplayOrderDataFromXmlNode(XmlReader reader, MetadataResult<T> itemResult, T item, XbmcMetadataOptions nfoConfiguration)
        {
            switch (reader.Name)
            {
                case "displayorder":
                    var displayOrder = reader.ReadNormalizedString();
                    if (!string.IsNullOrEmpty(displayOrder) && item is IHasDisplayOrder hasDisplayOrder)
                    {
                        hasDisplayOrder.DisplayOrder = displayOrder;
                    }

                    break;
                default:
                    FetchYearAndRatingDataFromXmlNode(reader, itemResult, item, nfoConfiguration);
                    break;
            }
        }

        private void FetchYearAndRatingDataFromXmlNode(XmlReader reader, MetadataResult<T> itemResult, T item, XbmcMetadataOptions nfoConfiguration)
        {
            switch (reader.Name)
            {
                case "year":
                    if (reader.TryReadInt(out var productionYear) && productionYear > 1850)
                    {
                        item.ProductionYear = productionYear;
                    }

                    break;
                case "rating":
                    var rating = reader.ReadElementContentAsString().Replace(',', '.');
                    // All external meta is saving this as '.' for decimal I believe...but just to be sure
                    if (float.TryParse(rating, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var communityRating))
                    {
                        item.CommunityRating = communityRating;
                    }

                    break;
                case "ratings":
                    FetchFromRatingsNode(reader, item);
                    break;
                // For NFO files that have a separate community rating tag instead of using the ratings node with a name, or standard rating tag
                default:
                    FetchCommunityRatingDataFromXmlNode(reader, itemResult, item, nfoConfiguration);
                    break;
            }
        }

        private void FetchCommunityRatingDataFromXmlNode(XmlReader reader, MetadataResult<T> itemResult, T item, XbmcMetadataOptions nfoConfiguration)
        {
            switch (reader.Name)
            {
                case "communityrating":
                    var communityRatingText = reader.ReadElementContentAsString().Replace(',', '.');
                    if (IsCommunityRatingInRange(communityRatingText, out var communityRatingValue))
                    {
                        item.CommunityRating = communityRatingValue;
                    }

                    break;
                default:
                    FetchReleaseDateDataFromXmlNode(reader, itemResult, item, nfoConfiguration);
                    break;
            }
        }

        private void FetchReleaseDateDataFromXmlNode(XmlReader reader, MetadataResult<T> itemResult, T item, XbmcMetadataOptions nfoConfiguration)
        {
            switch (reader.Name)
            {
                case "aired":
                case "formed":
                case "premiered":
                case "releasedate":
                    if (reader.TryReadDateTimeExact(nfoConfiguration.ReleaseDateFormat, out var releaseDate))
                    {
                        item.PremiereDate = releaseDate;

                        // Production year can already be set by the year tag
                        item.ProductionYear ??= releaseDate.Year;
                    }

                    break;
                default:
                    FetchEndDateDataFromXmlNode(reader, itemResult, item, nfoConfiguration);
                    break;
            }
        }

        private void FetchEndDateDataFromXmlNode(XmlReader reader, MetadataResult<T> itemResult, T item, XbmcMetadataOptions nfoConfiguration)
        {
            switch (reader.Name)
            {
                case "enddate":
                    if (reader.TryReadDateTimeExact(nfoConfiguration.ReleaseDateFormat, out var endDate))
                    {
                        item.EndDate = endDate;
                    }

                    break;
                default:
                    FetchGenreDataFromXmlNode(reader, itemResult, item);
                    break;
            }
        }
    }
}
