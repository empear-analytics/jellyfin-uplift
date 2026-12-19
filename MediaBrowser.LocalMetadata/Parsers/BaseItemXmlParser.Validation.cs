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
#pragma warning disable CS0618 // Type or member is obsolete - reading legacy XML format for backward compatibility
        private static bool IsValidLinkedChild(LinkedChild linkedItem)
        {
            return !string.IsNullOrWhiteSpace(linkedItem.Path) || !string.IsNullOrWhiteSpace(linkedItem.LibraryItemId);
        }
#pragma warning restore CS0618

        private static bool IsValidShareUserId(string? userId, out Guid guid)
        {
            guid = default;
            return !string.IsNullOrEmpty(userId) && Guid.TryParse(userId, out guid);
        }

        private static void FetchCommunityRating(XmlReader reader, T item)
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
        }

        private static void FetchRunTime(XmlReader reader, T item)
        {
            var runtimeText = reader.ReadNormalizedString();
            if (!string.IsNullOrEmpty(runtimeText))
            {
                if (int.TryParse(runtimeText.AsSpan().LeftPart(' '), NumberStyles.Integer, CultureInfo.InvariantCulture, out var runtime))
                {
                    item.RunTimeTicks = TimeSpan.FromMinutes(runtime).Ticks;
                }
            }
        }

        private static void FetchTagline(XmlReader reader, T item)
        {
            var val = reader.ReadNormalizedString();
            if (!string.IsNullOrEmpty(val))
            {
                item.Tagline = val;
            }
        }

        private static void FetchGenre(XmlReader reader, T item)
        {
            var genre = reader.ReadNormalizedString();
            if (!string.IsNullOrEmpty(genre))
            {
                item.AddGenre(genre);
            }
        }

        private static void FetchTag(XmlReader reader, List<string> tags)
        {
            var tag = reader.ReadNormalizedString();
            if (!string.IsNullOrEmpty(tag))
            {
                tags.Add(tag);
            }
        }

        private static void FetchTrailerUrl(XmlReader reader, T item)
        {
            var trailer = reader.ReadNormalizedString();
            if (!string.IsNullOrEmpty(trailer))
            {
                item.AddTrailerUrl(trailer);
            }
        }

        private static void FetchStudio(XmlReader reader, T item)
        {
            var studio = reader.ReadNormalizedString();
            if (!string.IsNullOrEmpty(studio))
            {
                item.AddStudio(studio);
            }
        }

        private static void FetchPerson(XmlReader reader, MetadataResult<T> item)
        {
            var person = reader.GetPersonFromXmlNode();
            if (person is not null)
            {
                item.AddPerson(person);
            }
        }
    }
}
