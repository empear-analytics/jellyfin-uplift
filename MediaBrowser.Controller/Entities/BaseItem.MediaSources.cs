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
    }
}
