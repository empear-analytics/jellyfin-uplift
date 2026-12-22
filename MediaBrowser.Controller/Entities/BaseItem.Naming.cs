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
        /// Creates the name of the sort.
        /// </summary>
        /// <returns>System.String.</returns>
        protected virtual string CreateSortName()
        {
            return GetSortName(Name, EnableAlphaNumericSorting, ConfigurationManager.Configuration);
        }

        /// <summary>
        /// Turns an item-by-name entity's name into a folder name every supported filesystem accepts.
        /// </summary>
        /// <param name="name">The entity's name.</param>
        /// <returns>The folder name.</returns>
        public static string GetItemByNameFolderName(string name)
        {
            // Trim the period at the end because windows will have a hard time with that
            var validName = FileSystem.GetValidFilename(name).Trim().TrimEnd('.');

            // Most Linux filesystems cap a path component at 255 bytes, so a name past that cannot be
            // turned into a folder at all - and an entity with no folder can never be created, which
            // leaves the credit behind it stuck: not refreshable, not deletable, retried on every scan.
            // Only broken provider data gets this long, but it still has to resolve to something, so
            // keep a readable prefix and let a hash of the whole name tell two of them apart.
            if (Encoding.UTF8.GetByteCount(validName) <= MaxItemByNameFolderNameBytes)
            {
                return validName;
            }

            var suffix = "-" + validName.GetMD5().ToString("N", CultureInfo.InvariantCulture);
            var budget = MaxItemByNameFolderNameBytes - suffix.Length;
            var length = Math.Min(validName.Length, budget);
            while (length > 0 && Encoding.UTF8.GetByteCount(validName.AsSpan(0, length)) > budget)
            {
                length--;
            }

            // Never cut a surrogate pair in half, the lone half is not a valid file name character.
            if (length > 0 && char.IsHighSurrogate(validName[length - 1]))
            {
                length--;
            }

            return string.Concat(validName.AsSpan(0, length).TrimEnd().TrimEnd('.'), suffix);
        }

        /// <summary>
        /// Cleans a raw name into its sortable form by applying the configured sort rules.
        /// </summary>
        /// <param name="name">The raw name to clean.</param>
        /// <param name="enableAlphaNumericSorting">Whether alphanumeric sorting rules should be applied.</param>
        /// <param name="configuration">The server configuration providing the sort rules.</param>
        /// <returns>The cleaned, sortable name, or <c>null</c> if <paramref name="name"/> is <c>null</c>.</returns>
        public static string GetSortName(string name, bool enableAlphaNumericSorting, ServerConfiguration configuration)
        {
            if (name is null)
            {
                return null; // some items may not have name filled in properly
            }

            if (!enableAlphaNumericSorting)
            {
                return name.TrimStart();
            }

            var sortable = name.Trim().ToLowerInvariant();

            foreach (var search in configuration.SortRemoveWords)
            {
                // Remove from beginning if a space follows
                if (sortable.StartsWith(search + " ", StringComparison.Ordinal))
                {
                    sortable = sortable.Remove(0, search.Length + 1);
                }

                // Remove from middle if surrounded by spaces
                sortable = sortable.Replace(" " + search + " ", " ", StringComparison.Ordinal);

                // Remove from end if preceeded by a space
                if (sortable.EndsWith(" " + search, StringComparison.Ordinal))
                {
                    sortable = sortable.Remove(sortable.Length - (search.Length + 1));
                }
            }

            foreach (var removeChar in configuration.SortRemoveCharacters)
            {
                sortable = sortable.Replace(removeChar, string.Empty, StringComparison.Ordinal);
            }

            foreach (var replaceChar in configuration.SortReplaceCharacters)
            {
                sortable = sortable.Replace(replaceChar, " ", StringComparison.Ordinal);
            }

            return ModifySortChunks(sortable);
        }

        internal static string ModifySortChunks(ReadOnlySpan<char> name)
        {
            static void AppendChunk(StringBuilder builder, bool isDigitChunk, ReadOnlySpan<char> chunk)
            {
                if (isDigitChunk && chunk.Length < 10)
                {
                    builder.Append('0', 10 - chunk.Length);
                }

                builder.Append(chunk);
            }

            if (name.IsEmpty)
            {
                return string.Empty;
            }

            var builder = new StringBuilder(name.Length);

            int chunkStart = 0;
            bool isDigitChunk = char.IsDigit(name[0]);
            for (int i = 0; i < name.Length; i++)
            {
                var isDigit = char.IsDigit(name[i]);
                if (isDigit != isDigitChunk)
                {
                    AppendChunk(builder, isDigitChunk, name.Slice(chunkStart, i - chunkStart));
                    chunkStart = i;
                    isDigitChunk = isDigit;
                }
            }

            AppendChunk(builder, isDigitChunk, name.Slice(chunkStart));

            // logger.LogDebug("ModifySortChunks Start: {0} End: {1}", name, builder.ToString());
            var result = builder.ToString().RemoveDiacritics();
            if (!result.All(char.IsAscii))
            {
                result = result.Transliterated();
            }

            return result;
        }
    }
}
