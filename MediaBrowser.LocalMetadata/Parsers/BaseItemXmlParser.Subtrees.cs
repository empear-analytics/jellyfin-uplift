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
        /// <summary>
        /// Fetches the data from persons node.
        /// </summary>
        /// <param name="reader">The reader.</param>
        /// <param name="item">The item.</param>
        private void FetchDataFromPersonsNode(XmlReader reader, MetadataResult<T> item)
        {
            reader.MoveToContent();
            reader.Read();

            // Loop through each element
            while (!reader.EOF && reader.ReadState == ReadState.Interactive)
            {
                if (reader.NodeType == XmlNodeType.Element)
                {
                    switch (reader.Name)
                    {
                        case "Person":
                        case "Actor":
                            var person = reader.GetPersonFromXmlNode();
                            if (person is not null)
                            {
                                item.AddPerson(person);
                            }

                            break;
                        default:
                            reader.Skip();
                            break;
                    }
                }
                else
                {
                    reader.Read();
                }
            }
        }

        private void FetchDataFromTrailersNode(XmlReader reader, T item)
        {
            reader.MoveToContent();
            reader.Read();

            // Loop through each element
            while (!reader.EOF && reader.ReadState == ReadState.Interactive)
            {
                if (reader.NodeType != XmlNodeType.Element)
                {
                    reader.Read();
                    continue;
                }

                switch (reader.Name)
                {
                    case "Trailer":
                        var trailer = reader.ReadNormalizedString();
                        if (!string.IsNullOrEmpty(trailer))
                        {
                            item.AddTrailerUrl(trailer);
                        }

                        break;
                    default:
                        reader.Skip();
                        break;
                }
            }
        }

        /// <summary>
        /// Fetches from studios node.
        /// </summary>
        /// <param name="reader">The reader.</param>
        /// <param name="item">The item.</param>
        private void FetchFromStudiosNode(XmlReader reader, T item)
        {
            reader.MoveToContent();
            reader.Read();

            // Loop through each element
            while (!reader.EOF && reader.ReadState == ReadState.Interactive)
            {
                if (reader.NodeType != XmlNodeType.Element)
                {
                    reader.Read();
                    continue;
                }

                switch (reader.Name)
                {
                    case "Studio":
                        var studio = reader.ReadNormalizedString();
                        if (!string.IsNullOrEmpty(studio))
                        {
                            item.AddStudio(studio);
                        }

                        break;
                    default:
                        reader.Skip();
                        break;
                }
            }
        }

        private static void FetchFullVideo3DFormat(Video video, string? val)
        {
            if (string.Equals("FTAB", val, StringComparison.OrdinalIgnoreCase))
            {
                video.Video3DFormat = Video3DFormat.FullTopAndBottom;
            }
            else if (string.Equals("FSBS", val, StringComparison.OrdinalIgnoreCase))
            {
                video.Video3DFormat = Video3DFormat.FullSideBySide;
            }
            else if (string.Equals("MVC", val, StringComparison.OrdinalIgnoreCase))
            {
                video.Video3DFormat = Video3DFormat.MVC;
            }
        }

        private bool ReadShareNode(XmlReader reader, List<PlaylistUserPermissions> list)
        {
            if (reader.NodeType == XmlNodeType.Element)
            {
                switch (reader.Name)
                {
                    case "Share":
                        {
                            if (reader.IsEmptyElement)
                            {
                                reader.Read();
                                return true;
                            }

                            using (var subReader = reader.ReadSubtree())
                            {
                                var child = GetShare(subReader);

                                if (child is not null)
                                {
                                    list.Add(child);
                                }
                            }

                            break;
                        }

                    default:
                        {
                            reader.Skip();
                            break;
                        }
                }
            }
            else
            {
                reader.Read();
            }

            return false;
        }

#pragma warning disable CS0618 // Type or member is obsolete - reading legacy XML format for backward compatibility
        private static bool IsValidLinkedChild(LinkedChild linkedItem)
        {
            return !string.IsNullOrWhiteSpace(linkedItem.Path) || !string.IsNullOrWhiteSpace(linkedItem.LibraryItemId);
        }
#pragma warning restore CS0618
    }
}
