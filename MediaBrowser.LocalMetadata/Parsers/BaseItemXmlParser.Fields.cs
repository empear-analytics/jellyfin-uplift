using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Xml;
using Jellyfin.Data.Enums;
using Jellyfin.Extensions;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Extensions;
using MediaBrowser.Controller.Playlists;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace MediaBrowser.LocalMetadata.Parsers
{
    public partial class BaseItemXmlParser<T>
        where T : BaseItem
    {
        private void FetchTextDataFromXmlNode(XmlReader reader, MetadataResult<T> itemResult, T item)
        {
            switch (reader.Name)
            {
                case "Overview":
                case "Description":
                    item.Overview = reader.ReadNormalizedString();
                    break;
                case "ContentRating":
                case "MPAARating":
                    item.OfficialRating = reader.ReadNormalizedString();
                    break;
                case "CustomRating":
                    item.CustomRating = reader.ReadNormalizedString();
                    break;
                case "LockData":
                    item.IsLocked = string.Equals(reader.ReadNormalizedString(), "true", StringComparison.OrdinalIgnoreCase);
                    break;
                default:
                    FetchDateDataFromXmlNode(reader, itemResult, item);
                    break;
            }
        }

        private void FetchDateDataFromXmlNode(XmlReader reader, MetadataResult<T> itemResult, T item)
        {
            switch (reader.Name)
            {
                case "Added":
                    if (reader.TryReadDateTime(out var dateCreated))
                    {
                        item.DateCreated = dateCreated;
                    }

                    break;
                case "BirthDate":
                case "PremiereDate":
                case "FirstAired":
                    if (reader.TryReadDateTimeExact("yyyy-MM-dd", out var firstAired))
                    {
                        item.PremiereDate = firstAired;
                        item.ProductionYear = firstAired.Year;
                    }

                    break;
                default:
                    FetchEndDateDataFromXmlNode(reader, itemResult, item);
                    break;
            }
        }

        private void FetchEndDateDataFromXmlNode(XmlReader reader, MetadataResult<T> itemResult, T item)
        {
            switch (reader.Name)
            {
                case "CriticRating":
                    {
                        var text = reader.ReadElementContentAsString();

                        if (float.TryParse(text, CultureInfo.InvariantCulture, out var value))
                        {
                            item.CriticRating = value;
                        }

                        break;
                    }

                case "DeathDate":
                case "EndDate":
                    if (reader.TryReadDateTimeExact("yyyy-MM-dd", out var endDate))
                    {
                        item.EndDate = endDate;
                    }

                    break;
                case "CollectionNumber":
                    var tmdbCollection = reader.ReadNormalizedString();
                    item.TrySetProviderId(MetadataProvider.TmdbCollection, tmdbCollection);

                    break;
                default:
                    FetchRatingDataFromXmlNode(reader, itemResult, item);
                    break;
            }
        }

        private void FetchRatingDataFromXmlNode(XmlReader reader, MetadataResult<T> itemResult, T item)
        {
            switch (reader.Name)
            {
                case "Trailer":
                    var trailer = reader.ReadNormalizedString();
                    if (!string.IsNullOrEmpty(trailer))
                    {
                        item.AddTrailerUrl(trailer);
                    }

                    break;
                case "Rating":
                case "IMDBrating":
                    {
                        var rating = reader.ReadNormalizedString();

                        if (!string.IsNullOrEmpty(rating))
                        {
                            // All external meta is saving this as '.' for decimal I believe...but just to be sure
                            if (float.TryParse(rating.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var val))
                            {
                                item.CommunityRating = val;
                            }
                        }

                        break;
                    }

                default:
                    FetchDisplayDataFromXmlNode(reader, itemResult, item);
                    break;
            }
        }

        private void FetchDisplayDataFromXmlNode(XmlReader reader, MetadataResult<T> itemResult, T item)
        {
            switch (reader.Name)
            {
                case "AspectRatio":
                    var aspectRatio = reader.ReadNormalizedString();
                    if (!string.IsNullOrEmpty(aspectRatio) && item is IHasAspectRatio hasAspectRatio)
                    {
                        hasAspectRatio.AspectRatio = aspectRatio;
                    }

                    break;
                case "DisplayOrder":
                    var displayOrder = reader.ReadNormalizedString();
                    if (!string.IsNullOrEmpty(displayOrder) && item is IHasDisplayOrder hasDisplayOrder)
                    {
                        hasDisplayOrder.DisplayOrder = displayOrder;
                    }

                    break;
                default:
                    FetchProfileDataFromXmlNode(reader, itemResult, item);
                    break;
            }
        }

        private void FetchProfileDataFromXmlNode(XmlReader reader, MetadataResult<T> itemResult, T item)
        {
            switch (reader.Name)
            {
                case "PlaceOfBirth":
                    var placeOfBirth = reader.ReadNormalizedString();
                    if (!string.IsNullOrEmpty(placeOfBirth) && item is Person person)
                    {
                        person.ProductionLocations = new[] { placeOfBirth };
                    }

                    break;
                case "RunningTime":
                    var runtimeText = reader.ReadNormalizedString();
                    if (!string.IsNullOrEmpty(runtimeText))
                    {
                        if (int.TryParse(runtimeText.AsSpan().LeftPart(' '), NumberStyles.Integer, CultureInfo.InvariantCulture, out var runtime))
                        {
                            item.RunTimeTicks = TimeSpan.FromMinutes(runtime).Ticks;
                        }
                    }

                    break;
                default:
                    FetchCreditDataFromXmlNode(reader, itemResult, item);
                    break;
            }
        }
    }
}
