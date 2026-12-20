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
        private void FetchCreditDataFromXmlNode(XmlReader reader, MetadataResult<T> itemResult, T item)
        {
            switch (reader.Name)
            {
                case "Network":
                    foreach (var name in reader.GetStringArray())
                    {
                        item.AddStudio(name);
                    }

                    break;
                case "Director":
                    foreach (var director in reader.GetPersonArray(PersonKind.Director))
                    {
                        itemResult.AddPerson(director);
                    }

                    break;
                case "Writer":
                    foreach (var writer in reader.GetPersonArray(PersonKind.Writer))
                    {
                        itemResult.AddPerson(writer);
                    }

                    break;
                default:
                    FetchCastDataFromXmlNode(reader, itemResult, item);
                    break;
            }
        }

        private void FetchCastDataFromXmlNode(XmlReader reader, MetadataResult<T> itemResult, T item)
        {
            switch (reader.Name)
            {
                case "Actors":
                    foreach (var actor in reader.GetPersonArray(PersonKind.Actor))
                    {
                        itemResult.AddPerson(actor);
                    }

                    break;
                case "GuestStars":
                    foreach (var guestStar in reader.GetPersonArray(PersonKind.GuestStar))
                    {
                        itemResult.AddPerson(guestStar);
                    }

                    break;
                case "Persons":
                    {
                        if (!reader.IsEmptyElement)
                        {
                            using var subtree = reader.ReadSubtree();
                            FetchDataFromPersonsNode(subtree, itemResult);
                        }
                        else
                        {
                            reader.Read();
                        }

                        break;
                    }

                default:
                    FetchTaglineDataFromXmlNode(reader, itemResult, item);
                    break;
            }
        }

        private void FetchTaglineDataFromXmlNode(XmlReader reader, MetadataResult<T> itemResult, T item)
        {
            switch (reader.Name)
            {
                case "TagLines":
                    {
                        if (!reader.IsEmptyElement)
                        {
                            using (var subtree = reader.ReadSubtree())
                            {
                                FetchFromTaglinesNode(subtree, item);
                            }
                        }
                        else
                        {
                            reader.Read();
                        }

                        break;
                    }

                case "Countries":
                    {
                        if (!reader.IsEmptyElement)
                        {
                            reader.Skip();
                        }
                        else
                        {
                            reader.Read();
                        }

                        break;
                    }

                case "Trailers":
                    {
                        if (!reader.IsEmptyElement)
                        {
                            using var subtree = reader.ReadSubtree();
                            FetchDataFromTrailersNode(subtree, item);
                        }
                        else
                        {
                            reader.Read();
                        }

                        break;
                    }

                default:
                    FetchGenreDataFromXmlNode(reader, itemResult, item);
                    break;
            }
        }

        private void FetchGenreDataFromXmlNode(XmlReader reader, MetadataResult<T> itemResult, T item)
        {
            switch (reader.Name)
            {
                case "Genres":
                    {
                        if (!reader.IsEmptyElement)
                        {
                            using var subtree = reader.ReadSubtree();
                            FetchFromGenresNode(subtree, item);
                        }
                        else
                        {
                            reader.Read();
                        }

                        break;
                    }

                case "Tags":
                    {
                        if (!reader.IsEmptyElement)
                        {
                            using var subtree = reader.ReadSubtree();
                            FetchFromTagsNode(subtree, item);
                        }
                        else
                        {
                            reader.Read();
                        }

                        break;
                    }

                case "Studios":
                    {
                        if (!reader.IsEmptyElement)
                        {
                            using var subtree = reader.ReadSubtree();
                            FetchFromStudiosNode(subtree, item);
                        }
                        else
                        {
                            reader.Read();
                        }

                        break;
                    }

                default:
                    FetchLockedFieldDataFromXmlNode(reader, itemResult, item);
                    break;
            }
        }

        private void FetchLockedFieldDataFromXmlNode(XmlReader reader, MetadataResult<T> itemResult, T item)
        {
            switch (reader.Name)
            {
                case "LockedFields":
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
                            }).Where(i => i.HasValue).Select(i => i!.Value).ToArray();
                        }

                        break;
                    }

                case "ProductionYear":
                    if (reader.TryReadInt(out var productionYear) && productionYear > 1850)
                    {
                        item.ProductionYear = productionYear;
                    }

                    break;
                default:
                    FetchShareDataFromXmlNode(reader, itemResult, item);
                    break;
            }
        }

        private void FetchShareDataFromXmlNode(XmlReader reader, MetadataResult<T> itemResult, T item)
        {
            switch (reader.Name)
            {
                case "Shares":
                    {
                        if (!reader.IsEmptyElement)
                        {
                            using var subtree = reader.ReadSubtree();
                            if (item is IHasShares hasShares)
                            {
                                FetchFromSharesNode(subtree, hasShares);
                            }
                        }
                        else
                        {
                            reader.Read();
                        }

                        break;
                    }

                default:
                    FetchOwnerDataFromXmlNode(reader, itemResult, item);
                    break;
            }
        }
    }
}
