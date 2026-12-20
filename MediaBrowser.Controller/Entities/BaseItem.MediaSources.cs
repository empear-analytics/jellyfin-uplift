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
        public virtual IReadOnlyList<MediaStream> GetMediaStreams()
        {
            return MediaSourceManager.GetMediaStreams(new MediaStreamQuery
            {
                ItemId = Id
            });
        }

        protected virtual bool IsActiveRecording()
        {
            return false;
        }

        public virtual IReadOnlyList<MediaSourceInfo> GetMediaSources(bool enablePathSubstitution)
        {
            if (SourceType == SourceType.Channel)
            {
                var sources = ChannelManager.GetStaticMediaSources(this, CancellationToken.None)
                           .ToList();

                if (sources.Count > 0)
                {
                    return sources;
                }
            }

            var list = GetAllItemsForMediaSources().ToList();
            var commonPrefix = GetCommonNamePrefix(list);
            var result = list.Select(i => GetVersionInfo(enablePathSubstitution, i.Item, i.MediaSourceType, commonPrefix)).ToList();

            if (IsActiveRecording())
            {
                MarkAsPlaceholders(result);
            }

            // The source belonging to the item being queried sorts first so it is the default the client plays.
            var selfId = Id.ToString("N", CultureInfo.InvariantCulture);

            return result
                .OrderByDescending(i => string.Equals(i.Id, selfId, StringComparison.OrdinalIgnoreCase))
                .ThenBy(i => i.VideoType == VideoType.VideoFile ? 0 : 1)
                .ThenBy(i => i.Video3DFormat.HasValue ? 1 : 0)
                .ThenByDescending(i => i, new MediaSourceWidthComparator())
                .ToArray();
        }

        private static void MarkAsPlaceholders(List<MediaSourceInfo> result)
        {
            foreach (var mediaSource in result)
            {
                mediaSource.Type = MediaSourceType.Placeholder;
            }
        }

        protected virtual IEnumerable<(BaseItem Item, MediaSourceType MediaSourceType)> GetAllItemsForMediaSources()
        {
            return Enumerable.Empty<(BaseItem, MediaSourceType)>();
        }

        private MediaSourceInfo GetVersionInfo(bool enablePathSubstitution, BaseItem item, MediaSourceType type, string commonPrefix = null)
        {
            ArgumentNullException.ThrowIfNull(item);

            var protocol = item.PathProtocol;
            var itemPath = item.Path;

            var info = new MediaSourceInfo
            {
                Id = item.Id.ToString("N", CultureInfo.InvariantCulture),
                Protocol = protocol ?? MediaProtocol.File,
                MediaStreams = MediaSourceManager.GetMediaStreams(item.Id),
                MediaAttachments = MediaSourceManager.GetMediaAttachments(item.Id),
                Name = GetMediaSourceName(item, commonPrefix),
                Path = enablePathSubstitution ? GetMappedPath(item, itemPath, protocol) : itemPath,
                RunTimeTicks = item.RunTimeTicks,
                Container = item.Container,
                Size = item.Size,
                Type = type,
                HasSegments = MediaSegmentManager.IsTypeSupported(item)
                    && (protocol is null or MediaProtocol.File)
                    && MediaSegmentManager.HasSegments(item.Id)
            };

            if (string.IsNullOrEmpty(info.Path))
            {
                info.Type = MediaSourceType.Placeholder;
            }

            if (info.Protocol == MediaProtocol.File)
            {
                info.ETag = item.DateModified.Ticks.ToString(CultureInfo.InvariantCulture).GetMD5().ToString("N", CultureInfo.InvariantCulture);
            }

            var video = item as Video;
            if (video is not null)
            {
                ApplyVideoSourceInfo(info, video, item, protocol);
            }

            SetContainerFromFilePath(info, item, protocol);

            ApplyDirectStreamSupport(info, video);

            info.Bitrate = item.TotalBitrate;
            info.InferTotalBitrate();

            return info;
        }

        private static void ApplyVideoSourceInfo(MediaSourceInfo info, Video video, BaseItem item, MediaProtocol? protocol)
        {
            info.IsoType = video.IsoType;
            info.VideoType = video.VideoType;
            info.Video3DFormat = video.Video3DFormat;
            info.Timestamp = video.Timestamp;

            ApplyShortcutPath(info, video);

            if (string.IsNullOrEmpty(info.Container))
            {
                if (video.VideoType == VideoType.VideoFile || video.VideoType == VideoType.Iso)
                {
                    if (protocol.HasValue && protocol.Value == MediaProtocol.File)
                    {
                        info.Container = System.IO.Path.GetExtension(item.Path).TrimStart('.');
                    }
                }
            }
        }

        private static void ApplyShortcutPath(MediaSourceInfo info, Video video)
        {
            if (video.IsShortcut && !string.IsNullOrEmpty(video.ShortcutPath))
            {
                var shortcutProtocol = MediaSourceManager.GetPathProtocol(video.ShortcutPath);

                // Only allow remote shortcut paths — local file paths in .strm files
                // could be used to read arbitrary files from the server.
                if (shortcutProtocol != MediaProtocol.File)
                {
                    info.IsRemote = true;
                    info.Path = video.ShortcutPath;
                    info.Protocol = shortcutProtocol;
                }
            }
        }

        private static void SetContainerFromFilePath(MediaSourceInfo info, BaseItem item, MediaProtocol? protocol)
        {
            if (string.IsNullOrEmpty(info.Container))
            {
                if (protocol.HasValue && protocol.Value == MediaProtocol.File)
                {
                    info.Container = System.IO.Path.GetExtension(item.Path).TrimStart('.');
                }
            }
        }

        private static void ApplyDirectStreamSupport(MediaSourceInfo info, Video video)
        {
            if (info.SupportsDirectStream && !string.IsNullOrEmpty(info.Path))
            {
                info.SupportsDirectStream = MediaSourceManager.SupportsDirectStream(info.Path, info.Protocol);
            }

            if (video is not null && video.VideoType != VideoType.VideoFile)
            {
                info.SupportsDirectStream = false;
            }
        }

        internal string GetMediaSourceName(BaseItem item, string commonPrefix = null)
        {
            var terms = new List<string>();

            var path = item.Path;
            if (item.IsFileProtocol && !string.IsNullOrEmpty(path))
            {
                AddFileNameVersionTerms(terms, path, commonPrefix);
            }

            if (terms.Count == 0)
            {
                terms.Add(item.Name);
            }

            if (item is Video video)
            {
                AddVideoFormatTerms(terms, video);
            }

            return string.Join('/', terms);
        }

        private void AddFileNameVersionTerms(List<string> terms, string path, string commonPrefix)
        {
            var displayName = System.IO.Path.GetFileNameWithoutExtension(path);

            // Prefer the suffix that differs from the other versions: strip the prefix shared by
            // all sibling files. This works regardless of folder layout, so it also labels episode
            // versions that share a season folder (e.g. "Greyscale" instead of the full
            // "Show - S01E02 - Title - Greyscale"). The prefix is already retreated to a delimiter
            // boundary (see GetCommonVersionPrefix).
            if (IsLabelledByCommonPrefix(displayName, commonPrefix))
            {
                AddVersionLabelTerm(terms, displayName, commonPrefix);
            }

            // Fall back to the containing folder name (the common layout for movie versions, and
            // the path taken when no common prefix could be derived).
            if (terms.Count == 0 && HasLocalAlternateVersions)
            {
                var containingFolderName = System.IO.Path.GetFileName(ContainingFolderPath);
                if (displayName.Length > containingFolderName.Length && displayName.StartsWith(containingFolderName, StringComparison.OrdinalIgnoreCase))
                {
                    AddVersionLabelTerm(terms, displayName, containingFolderName);
                }
            }

            if (terms.Count == 0)
            {
                terms.Add(displayName);
            }
        }

        private static bool IsLabelledByCommonPrefix(string displayName, string commonPrefix)
        {
            return !string.IsNullOrEmpty(commonPrefix)
                && displayName.Length > commonPrefix.Length
                && displayName.StartsWith(commonPrefix, StringComparison.OrdinalIgnoreCase);
        }

        private static void AddVersionLabelTerm(List<string> terms, string displayName, string prefix)
        {
            var name = displayName.AsSpan(prefix.Length).TrimStart([' ', .. VersionDelimiters]);
            if (!name.IsWhiteSpace())
            {
                terms.Add(name.ToString());
            }
        }

        private static void AddVideoFormatTerms(List<string> terms, Video video)
        {
            if (video.Video3DFormat.HasValue)
            {
                terms.Add("3D");
            }

            if (video.VideoType == VideoType.BluRay)
            {
                terms.Add("Bluray");
            }
            else if (video.VideoType == VideoType.Dvd)
            {
                terms.Add("DVD");
            }
            else if (video.VideoType == VideoType.Iso)
            {
                if (video.IsoType.HasValue)
                {
                    if (video.IsoType.Value == IsoType.BluRay)
                    {
                        terms.Add("Bluray");
                    }
                    else if (video.IsoType.Value == IsoType.Dvd)
                    {
                        terms.Add("DVD");
                    }
                }
                else
                {
                    terms.Add("ISO");
                }
            }
        }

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

        private static string RetreatToVersionDelimiter(string prefix, IReadOnlyList<string> fileNames)
        {
            // Retreat to the last structural delimiter ('-', '_', '.'), skipping dots that are
            // decimal points within a number rather than delimiters (see IsDecimalPoint).
            var cut = prefix.Length;
            while (ShouldRetreatPast(prefix, cut, fileNames))
            {
                cut--;
            }

            if (cut == 0)
            {
                cut = prefix.Length;
                while (cut > 0 && prefix[cut - 1] != ' ')
                {
                    cut--;
                }
            }

            prefix = prefix[..cut];
            return prefix;
        }

        private static bool ShouldRetreatPast(string prefix, int cut, IReadOnlyList<string> fileNames)
        {
            return cut > 0
                && (Array.IndexOf(VersionDelimiters, prefix[cut - 1]) < 0
                    || IsDecimalPoint(prefix, cut - 1, fileNames));
        }

        private static bool IsNotDigitBeforeDot(string prefix, int index)
        {
            return index == 0 || prefix[index] != '.' || !char.IsDigit(prefix[index - 1]);
        }

        private static bool IsDecimalPoint(string prefix, int index, IReadOnlyList<string> fileNames)
        {
            if (IsNotDigitBeforeDot(prefix, index))
            {
                return false;
            }

            if (index + 1 < prefix.Length)
            {
                return char.IsDigit(prefix[index + 1]);
            }

            // The dot ends the prefix, so the character after it is the first one that differs between
            // the versions: only a decimal point when every version continues the number.
            for (var i = 0; i < fileNames.Count; i++)
            {
                if (fileNames[i].Length <= index + 1 || !char.IsDigit(fileNames[i][index + 1]))
                {
                    return false;
                }
            }

            return true;
        }
    }
}
