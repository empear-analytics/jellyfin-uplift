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
        private void FetchCountryCodeAndLockedFieldsDataFromXmlNode(XmlReader reader, MetadataResult<T> itemResult, T item, XbmcMetadataOptions nfoConfiguration)
        {
            switch (reader.Name)
            {
                case "countrycode":
                    item.PreferredMetadataCountryCode = reader.ReadNormalizedString();
                    break;
                case "lockedfields":
                    {
                        var val = reader.ReadElementContentAsString();

                        if (!string.IsNullOrWhiteSpace(val))
                        {
                            item.LockedFields = val.Split('|').Select(i =>
                            {
                                if (Enum.TryParse(i, true, out MetadataField field))
                                {
                                    return (MetadataField?)field;
                                }

                                return null;
                            }).OfType<MetadataField>().ToArray();
                        }

                        break;
                    }

                default:
                    FetchTaglineCountryAndRatingDataFromXmlNode(reader, itemResult, item, nfoConfiguration);
                    break;
            }
        }

        private void FetchTaglineCountryAndRatingDataFromXmlNode(XmlReader reader, MetadataResult<T> itemResult, T item, XbmcMetadataOptions nfoConfiguration)
        {
            switch (reader.Name)
            {
                case "tagline":
                    item.Tagline = reader.ReadNormalizedString();
                    break;
                case "country":
                    {
                        var val = reader.ReadElementContentAsString();

                        if (!string.IsNullOrWhiteSpace(val))
                        {
                            item.ProductionLocations = val.Split('/')
                                .Select(i => i.Trim())
                                .Where(i => !string.IsNullOrWhiteSpace(i))
                                .ToArray();
                        }

                        break;
                    }

                case "mpaa":
                    item.OfficialRating = reader.ReadNormalizedString();
                    break;
                default:
                    FetchRatingAndRuntimeDataFromXmlNode(reader, itemResult, item, nfoConfiguration);
                    break;
            }
        }

        private void FetchRatingAndRuntimeDataFromXmlNode(XmlReader reader, MetadataResult<T> itemResult, T item, XbmcMetadataOptions nfoConfiguration)
        {
            switch (reader.Name)
            {
                case "customrating":
                    item.CustomRating = reader.ReadNormalizedString();
                    break;
                case "runtime":
                    var runtimeText = reader.ReadElementContentAsString();
                    if (int.TryParse(runtimeText.AsSpan().LeftPart(' '), NumberStyles.Integer, CultureInfo.InvariantCulture, out var runtime))
                    {
                        item.RunTimeTicks = TimeSpan.FromMinutes(runtime).Ticks;
                    }

                    break;
                case "aspectratio":
                    var aspectRatio = reader.ReadNormalizedString();
                    if (!string.IsNullOrEmpty(aspectRatio) && item is IHasAspectRatio hasAspectRatio)
                    {
                        hasAspectRatio.AspectRatio = aspectRatio;
                    }

                    break;
                default:
                    FetchStudioAndPeopleDataFromXmlNode(reader, itemResult, item, nfoConfiguration);
                    break;
            }
        }

        private void FetchStudioAndPeopleDataFromXmlNode(XmlReader reader, MetadataResult<T> itemResult, T item, XbmcMetadataOptions nfoConfiguration)
        {
            switch (reader.Name)
            {
                case "lockdata":
                    item.IsLocked = string.Equals(reader.ReadElementContentAsString(), "true", StringComparison.OrdinalIgnoreCase);
                    break;
                case "studio":
                    var studio = reader.ReadNormalizedString();
                    if (!string.IsNullOrEmpty(studio))
                    {
                        item.AddStudio(studio);
                    }

                    break;
                case "director":
                    foreach (var director in reader.GetPersonArray(PersonKind.Director))
                    {
                        itemResult.AddPerson(director);
                    }

                    break;
                case "credits":
                    {
                        ReadCreditsFromXmlNode(reader, itemResult);
                        break;
                    }

                default:
                    FetchWriterAndActorDataFromXmlNode(reader, itemResult, item, nfoConfiguration);
                    break;
            }
        }

        private static void ReadCreditsFromXmlNode(XmlReader reader, MetadataResult<T> itemResult)
        {
            var val = reader.ReadElementContentAsString();

            if (!string.IsNullOrWhiteSpace(val))
            {
                var parts = val.Split('/').Select(i => i.Trim())
                    .Where(i => !string.IsNullOrEmpty(i));

                foreach (var p in parts.Select(v => new PersonInfo { Name = v.Trim(), Type = PersonKind.Writer }))
                {
                    if (string.IsNullOrWhiteSpace(p.Name))
                    {
                        continue;
                    }

                    itemResult.AddPerson(p);
                }
            }
        }

        private void FetchWriterAndActorDataFromXmlNode(XmlReader reader, MetadataResult<T> itemResult, T item, XbmcMetadataOptions nfoConfiguration)
        {
            switch (reader.Name)
            {
                case "writer":
                    foreach (var writer in reader.GetPersonArray(PersonKind.Writer))
                    {
                        itemResult.AddPerson(writer);
                    }

                    break;
                case "actor":
                    var person = reader.GetPersonFromXmlNode();
                    if (person is not null)
                    {
                        itemResult.AddPerson(person);
                    }

                    break;
                default:
                    FetchTrailerDataFromXmlNode(reader, itemResult, item, nfoConfiguration);
                    break;
            }
        }
    }
}
