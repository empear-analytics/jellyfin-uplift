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
    }
}
