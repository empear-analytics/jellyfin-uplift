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
        private void FetchOwnerDataFromXmlNode(XmlReader reader, MetadataResult<T> itemResult, T item)
        {
            switch (reader.Name)
            {
                case "OwnerUserId":
                    {
                        var val = reader.ReadNormalizedString();

                        if (Guid.TryParse(val, out var guid) && !guid.Equals(Guid.Empty))
                        {
                            if (item is Playlist playlist)
                            {
                                playlist.OwnerUserId = guid;
                            }
                        }

                        break;
                    }

                default:
                    FetchFormat3DDataFromXmlNode(reader, itemResult, item);
                    break;
            }
        }

        private void FetchFormat3DDataFromXmlNode(XmlReader reader, MetadataResult<T> itemResult, T item)
        {
            switch (reader.Name)
            {
                case "Format3D":
                    {
                        var val = reader.ReadNormalizedString();

                        if (item is Video video)
                        {
                            if (string.Equals("HSBS", val, StringComparison.OrdinalIgnoreCase))
                            {
                                video.Video3DFormat = Video3DFormat.HalfSideBySide;
                            }
                            else if (string.Equals("HTAB", val, StringComparison.OrdinalIgnoreCase))
                            {
                                video.Video3DFormat = Video3DFormat.HalfTopAndBottom;
                            }
                            else if (string.Equals("FTAB", val, StringComparison.OrdinalIgnoreCase))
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

                        break;
                    }

                default:
                    {
                        string readerName = reader.Name;
                        if (_validProviderIds!.TryGetValue(readerName, out string? providerIdValue))
                        {
                            var id = reader.ReadNormalizedString();
                            item.TrySetProviderId(providerIdValue, id);
                        }
                        else
                        {
                            reader.Skip();
                        }

                        break;
                    }
            }
        }

        private void FetchFromSharesNode(XmlReader reader, IHasShares item)
        {
            var list = new List<PlaylistUserPermissions>();

            reader.MoveToContent();
            reader.Read();

            // Loop through each element
            while (!reader.EOF && reader.ReadState == ReadState.Interactive)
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
                                    continue;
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
            }

            item.Shares = [.. list];
        }

        /// <summary>
        /// Fetches from taglines node.
        /// </summary>
        /// <param name="reader">The reader.</param>
        /// <param name="item">The item.</param>
        private void FetchFromTaglinesNode(XmlReader reader, T item)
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
                    case "Tagline":
                        var val = reader.ReadNormalizedString();
                        if (!string.IsNullOrEmpty(val))
                        {
                            item.Tagline = val;
                        }

                        break;
                    default:
                        reader.Skip();
                        break;
                }
            }
        }

        /// <summary>
        /// Fetches from genres node.
        /// </summary>
        /// <param name="reader">The reader.</param>
        /// <param name="item">The item.</param>
        private void FetchFromGenresNode(XmlReader reader, T item)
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
                    case "Genre":
                        var genre = reader.ReadNormalizedString();
                        if (!string.IsNullOrEmpty(genre))
                        {
                            item.AddGenre(genre);
                        }

                        break;
                    default:
                        reader.Skip();
                        break;
                }
            }
        }

        private void FetchFromTagsNode(XmlReader reader, BaseItem item)
        {
            reader.MoveToContent();
            reader.Read();

            var tags = new List<string>();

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
                    case "Tag":
                        var tag = reader.ReadNormalizedString();
                        if (!string.IsNullOrEmpty(tag))
                        {
                            tags.Add(tag);
                        }

                        break;
                    default:
                        reader.Skip();
                        break;
                }
            }

            item.Tags = tags.Distinct(StringComparer.Ordinal).ToArray();
        }
    }
}
