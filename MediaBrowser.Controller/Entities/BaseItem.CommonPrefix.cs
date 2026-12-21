#nullable disable

#pragma warning disable CS1591, SA1401

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Extensions;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.Channels;
using MediaBrowser.Controller.Chapters;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaSegments;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Globalization;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Library;
using MediaBrowser.Model.LiveTv;
using MediaBrowser.Model.MediaInfo;
using Microsoft.Extensions.Logging;

namespace MediaBrowser.Controller.Entities
{
    public abstract partial class BaseItem
    {
        /// <summary>
        /// Derives the prefix shared by the supplied media source items' file names, used to strip the
        /// common part and surface a short version label per source. Returns null when there are fewer
        /// than two file-based sources, since there is nothing to differentiate.
        /// </summary>
        /// <param name="items">The media source items.</param>
        /// <returns>The shared prefix, or null when no useful prefix exists.</returns>
        private static string GetCommonNamePrefix(IReadOnlyList<(BaseItem Item, MediaSourceType MediaSourceType)> items)
        {
            var fileNames = new List<string>();
            foreach (var (item, _) in items)
            {
                if (item.IsFileProtocol && !string.IsNullOrEmpty(item.Path))
                {
                    fileNames.Add(System.IO.Path.GetFileNameWithoutExtension(item.Path));
                }
            }

            if (fileNames.Count < 2)
            {
                return null;
            }

            var prefix = GetCommonVersionPrefix(fileNames);
            return string.IsNullOrEmpty(prefix) ? null : prefix;
        }

        /// <summary>
        /// Computes the case-insensitive longest common prefix of the supplied version file names,
        /// retreated to the last delimiter boundary. Retreating keeps the differing suffix intact:
        /// it avoids slicing through a word every version shares (e.g. "Grey" in "Greyscale" and
        /// "Greyish") while still trimming the common part when every version is suffixed (e.g.
        /// "- Greyscale" / "- Colorized"). It prefers a structural delimiter ('-', '_', '.') so a
        /// token shared by the descriptors but separated only by spaces (e.g. a common "2160p ") is
        /// kept in the label, falling back to a space only when no structural delimiter is shared. The
        /// separators mirror the version delimiters recognised by the naming layer (Emby.Naming
        /// VideoFlagDelimiters), except that a dot between digits is a decimal point rather than a
        /// delimiter, so numeric version labels stay whole.
        /// </summary>
        /// <param name="fileNames">The version file names without extension; must contain at least one entry.</param>
        /// <returns>The shared prefix retreated to a separator boundary, or an empty string when none is shared.</returns>
        internal static string GetCommonVersionPrefix(IReadOnlyList<string> fileNames)
        {
            var prefix = GetCaseInsensitiveCommonPrefix(fileNames);

            // If the common prefix is itself a whole file name then one version is unlabelled (the
            // base name); the boundary already sits at the end of that name, so don't retreat into it.
            var prefixIsWholeName = IsWholeFileName(prefix, fileNames);

            if (!prefixIsWholeName)
            {
                prefix = RetreatToVersionDelimiter(prefix, fileNames);
            }

            return prefix;
        }

        private static string GetCaseInsensitiveCommonPrefix(IReadOnlyList<string> fileNames)
        {
            var prefix = fileNames[0];
            for (var i = 1; i < fileNames.Count && prefix.Length > 0; i++)
            {
                var name = fileNames[i];
                var length = Math.Min(prefix.Length, name.Length);
                var common = 0;
                while (common < length && char.ToUpperInvariant(prefix[common]) == char.ToUpperInvariant(name[common]))
                {
                    common++;
                }

                prefix = prefix[..common];
            }

            return prefix;
        }

        private static bool IsWholeFileName(string prefix, IReadOnlyList<string> fileNames)
        {
            var prefixIsWholeName = false;
            for (var i = 0; i < fileNames.Count; i++)
            {
                if (fileNames[i].Length == prefix.Length)
                {
                    prefixIsWholeName = true;
                    break;
                }
            }

            return prefixIsWholeName;
        }
    }
}
