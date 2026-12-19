#nullable disable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Emby.Naming.Common;
using Emby.Naming.Video;
using Jellyfin.Data.Enums;
using Jellyfin.Extensions;
using MediaBrowser.Controller.Drawing;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Resolvers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.Logging;

namespace Emby.Server.Implementations.Library.Resolvers.Movies
{
    /// <summary>
    /// Class MovieResolver.
    /// </summary>
    public partial class MovieResolver : BaseVideoResolver<Video>, IMultiItemResolver
    {
        private readonly IImageProcessor _imageProcessor;
        private readonly VideoListResolver _videoListResolver;

        private static readonly CollectionType[] _validCollectionTypes =
        [
            CollectionType.movies,
            CollectionType.homevideos,
            CollectionType.musicvideos,
            CollectionType.tvshows,
            CollectionType.photos
        ];

        /// <summary>
        /// Initializes a new instance of the <see cref="MovieResolver"/> class.
        /// </summary>
        /// <param name="imageProcessor">The image processor.</param>
        /// <param name="logger">The logger.</param>
        /// <param name="namingOptions">The naming options.</param>
        /// <param name="directoryService">The directory service.</param>
        /// <param name="videoListResolver">The video list resolver.</param>
        public MovieResolver(IImageProcessor imageProcessor, ILogger<MovieResolver> logger, NamingOptions namingOptions, IDirectoryService directoryService, VideoListResolver videoListResolver)
            : base(logger, namingOptions, directoryService)
        {
            _imageProcessor = imageProcessor;
            _videoListResolver = videoListResolver;
        }

        /// <summary>
        /// Gets the priority.
        /// </summary>
        /// <value>The priority.</value>
        public override ResolverPriority Priority => ResolverPriority.Fourth;

        [GeneratedRegex(@"\bsample\b", RegexOptions.IgnoreCase)]
        private static partial Regex IsIgnoredRegex();

        /// <inheritdoc />
        public MultiItemResolverResult ResolveMultiple(
            Folder parent,
            List<FileSystemMetadata> files,
            CollectionType? collectionType,
            IDirectoryService directoryService)
        {
            var result = ResolveMultipleInternal(parent, files, collectionType);

            if (result is not null)
            {
                foreach (var item in result.Items)
                {
                    SetInitialItemValues((Video)item, null);
                }
            }

            return result;
        }

        /// <summary>
        /// Resolves the specified args.
        /// </summary>
        /// <param name="args">The args.</param>
        /// <returns>Video.</returns>
        protected override Video Resolve(ItemResolveArgs args)
        {
            var collectionType = args.GetCollectionType();

            // Find movies with their own folders
            if (args.IsDirectory)
            {
                return ResolveDirectory(args, collectionType);
            }

            if (args.Parent is null)
            {
                return base.Resolve(args);
            }

            if (IsInvalid(args.Parent, collectionType))
            {
                return null;
            }

            return ResolveFileItem(args, collectionType);
        }

        private Video ResolveFileItem(ItemResolveArgs args, CollectionType? collectionType)
        {
            Video item = null;

            if (collectionType == CollectionType.musicvideos)
            {
                item = ResolveVideo<MusicVideo>(args, false);
            }

            // To find a movie file, the collection type must be movies or boxsets
            else if (collectionType == CollectionType.movies)
            {
                item = ResolveVideo<Movie>(args, true);
            }
            else if (IsHomeVideosOrPhotos(collectionType))
            {
                item = ResolveVideo<Video>(args, false);
            }
            else if (collectionType is null)
            {
                if (args.HasParent<Series>())
                {
                    return null;
                }

                item = ResolveVideo<Video>(args, false);
            }

            return IgnoreExtra(item);
        }

        private static bool IsOwnedOrInSeries(ItemResolveArgs args)
        {
            // Owned items will be caught by the video extra resolver
            if (args.Parent is null)
            {
                return true;
            }

            if (args.HasParent<Series>())
            {
                return true;
            }

            return false;
        }

        private static bool IsHomeVideosOrPhotos(CollectionType? collectionType)
        {
            return collectionType == CollectionType.homevideos || collectionType == CollectionType.photos;
        }

        private static Video IgnoreExtra(Video item)
        {
            // Ignore extras
            if (item?.ExtraType is not null)
            {
                return null;
            }

            if (item is not null)
            {
                item.IsInMixedFolder = true;
            }

            return item;
        }

        private Video ResolveDirectory(ItemResolveArgs args, CollectionType? collectionType)
        {
            if (IsInvalid(args.Parent, collectionType))
            {
                return null;
            }

            Video movie = null;
            var files = args.GetActualFileSystemChildren().ToList();

            if (collectionType == CollectionType.musicvideos)
            {
                movie = FindMovie<MusicVideo>(args, new MovieSource(args.Path, args.Parent, files), DirectoryService, new MovieNaming(collectionType, false));
            }

            if (collectionType == CollectionType.homevideos)
            {
                movie = FindMovie<Video>(args, new MovieSource(args.Path, args.Parent, files), DirectoryService, new MovieNaming(collectionType, false));
            }

            if (collectionType is null)
            {
                if (IsOwnedOrInSeries(args))
                {
                    return null;
                }

                movie = FindMovie<Movie>(args, new MovieSource(args.Path, args.Parent, files), DirectoryService, new MovieNaming(collectionType, true));
            }

            if (collectionType == CollectionType.movies)
            {
                movie = FindMovie<Movie>(args, new MovieSource(args.Path, args.Parent, files), DirectoryService, new MovieNaming(collectionType, true));
            }

            // ignore extras
            return movie?.ExtraType is null ? movie : null;
        }

        private MultiItemResolverResult ResolveMultipleInternal(
            Folder parent,
            List<FileSystemMetadata> files,
            CollectionType? collectionType)
        {
            if (IsInvalid(parent, collectionType))
            {
                return null;
            }

            if (collectionType is CollectionType.musicvideos)
            {
                return ResolveVideos<MusicVideo>(parent, files, new VideoResolveOptions(true, collectionType, false));
            }

            if (IsHomeVideosOrPhotos(collectionType))
            {
                return ResolveVideos<Video>(parent, files, new VideoResolveOptions(false, collectionType, false));
            }

            if (collectionType is null)
            {
                return ResolveUntypedVideos(parent, files, collectionType);
            }

            if (collectionType == CollectionType.movies)
            {
                return ResolveVideos<Movie>(parent, files, new VideoResolveOptions(true, collectionType, true));
            }

            if (collectionType == CollectionType.tvshows)
            {
                return ResolveVideos<Episode>(parent, files, new VideoResolveOptions(true, collectionType, true));
            }

            return null;
        }

        private MultiItemResolverResult ResolveUntypedVideos(Folder parent, List<FileSystemMetadata> files, CollectionType? collectionType)
        {
            // Owned items should just use the plain video type
            if (parent is null)
            {
                return ResolveVideos<Video>(parent, files, new VideoResolveOptions(false, collectionType, false));
            }

            if (parent is Series || parent.GetParents().OfType<Series>().Any())
            {
                return null;
            }

            return ResolveVideos<Movie>(parent, files, new VideoResolveOptions(false, collectionType, true));
        }

        private MultiItemResolverResult ResolveVideos<T>(
            Folder parent,
            IEnumerable<FileSystemMetadata> fileSystemEntries,
            VideoResolveOptions options)
            where T : Video, new()
        {
            var files = new List<FileSystemMetadata>();
            var leftOver = new List<FileSystemMetadata>();
            var hasCollectionType = options.CollectionType is not null;

            // Loop through each child file/folder and see if we find a video
            foreach (var child in fileSystemEntries)
            {
                if (SortEntryUnlessAmbiguousNfo(child, hasCollectionType, files, leftOver))
                {
                    return null;
                }
            }

            var videoInfos = files
                .Select(i => VideoResolver.Resolve(i.FullName, i.IsDirectory, NamingOptions, options.ParseName, parent.ContainingFolderPath))
                .Where(f => f is not null)
                .ToList();

            var resolverResult = _videoListResolver.Resolve(videoInfos, options.SupportMultiEditions, options.ParseName, parent.ContainingFolderPath, options.CollectionType);

            var context = new ResolvedVideosContext(parent, files, options.ParseName);
            return BuildVideosResult<T>(context, resolverResult, leftOver);
        }

        private MultiItemResolverResult BuildVideosResult<T>(ResolvedVideosContext context, IReadOnlyList<VideoInfo> resolverResult, List<FileSystemMetadata> leftOver)
            where T : Video, new()
        {
            var result = new MultiItemResolverResult
            {
                ExtraFiles = leftOver
            };

            var isInMixedFolder = resolverResult.Count > 1 || context.Parent?.IsTopParent == true;

            foreach (var video in resolverResult)
            {
                var firstVideo = video.Files[0];
                var path = firstVideo.Path;
                if (video.ExtraType is not null)
                {
                    result.ExtraFiles.Add(context.Files.Find(f => string.Equals(f.FullName, path, StringComparison.OrdinalIgnoreCase)));
                    continue;
                }

                var additionalParts = video.Files.Count > 1 ? video.Files.Skip(1).Select(i => i.Path).ToArray() : Array.Empty<string>();

                var videoItem = new T
                {
                    Path = path,
                    IsInMixedFolder = isInMixedFolder,
                    ProductionYear = video.Year,
                    Name = context.ParseName ? video.Name : firstVideo.Name,
                    AdditionalParts = additionalParts,
                    LocalAlternateVersions = video.AlternateVersions.Select(av => av.Files[0].Path).ToArray()
                };

                SetVideoType(videoItem, firstVideo);
                Set3DFormat(videoItem, firstVideo);

                result.Items.Add(videoItem);
            }

            result.ExtraFiles.AddRange(context.Files.Where(i => !ContainsFile(resolverResult, i)));

            return result;
        }

        private static bool SortEntryUnlessAmbiguousNfo(FileSystemMetadata child, bool hasCollectionType, List<FileSystemMetadata> files, List<FileSystemMetadata> leftOver)
        {
            // This is a hack but currently no better way to resolve a sometimes ambiguous situation
            if (!hasCollectionType)
            {
                if (IsSeriesOrSeasonNfo(child))
                {
                    return true;
                }
            }

            if (child.IsDirectory)
            {
                leftOver.Add(child);
            }
            else if (!IsIgnoredRegex().IsMatch(child.Name))
            {
                files.Add(child);
            }

            return false;
        }

        private static bool IsSeriesOrSeasonNfo(FileSystemMetadata child)
        {
            return string.Equals(child.Name, "tvshow.nfo", StringComparison.OrdinalIgnoreCase)
                || string.Equals(child.Name, "season.nfo", StringComparison.OrdinalIgnoreCase);
        }

        private static bool ContainsFile(IReadOnlyList<VideoInfo> result, FileSystemMetadata file)
        {
            for (var i = 0; i < result.Count; i++)
            {
                var current = result[i];
                for (var j = 0; j < current.Files.Count; j++)
                {
                    if (ContainsFile(current.Files[j], file))
                    {
                        return true;
                    }
                }

                if (ContainsFileInAlternateVersions(current, file))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool ContainsFileInAlternateVersions(VideoInfo current, FileSystemMetadata file)
        {
            for (var j = 0; j < current.AlternateVersions.Count; j++)
            {
                var alternate = current.AlternateVersions[j];
                for (var k = 0; k < alternate.Files.Count; k++)
                {
                    if (ContainsFile(alternate.Files[k], file))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private static bool ContainsFile(VideoFileInfo result, FileSystemMetadata file)
        {
            return string.Equals(result.Path, file.FullName, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Sets the initial item values.
        /// </summary>
        /// <param name="item">The item.</param>
        /// <param name="args">The args.</param>
        protected override void SetInitialItemValues(Video item, ItemResolveArgs args)
        {
            base.SetInitialItemValues(item, args);

            SetProviderIdsFromPath(item);
        }

        /// <summary>
        /// Sets the provider id from path.
        /// </summary>
        /// <param name="item">The item.</param>
        private static void SetProviderIdsFromPath(Video item)
        {
            if (item is Movie || item is MusicVideo)
            {
                // We need to only look at the name of this actual item (not parents)
                var justName = item.IsInMixedFolder ? Path.GetFileName(item.Path.AsSpan()) : Path.GetFileName(item.ContainingFolderPath.AsSpan());

                // The fallback filename is only used when the item isn't in a mixed folder
                var fileName = item.IsInMixedFolder ? ReadOnlySpan<char>.Empty : Path.GetFileName(item.Path.AsSpan());

                item.TrySetProviderId(MetadataProvider.Tmdb, GetIdFromNameOrPath(justName, fileName, "tmdbid"));
                item.TrySetProviderId(MetadataProvider.Tvdb, GetIdFromNameOrPath(justName, fileName, "tvdbid"));

                string GetIdFromNameOrPath(ReadOnlySpan<char> name, ReadOnlySpan<char> fallbackName, string attribute)
                {
                    var id = name.GetAttributeValue(attribute);

                    // If not in a mixed folder and ID not found in folder path, check filename
                    if (string.IsNullOrEmpty(id) && !item.IsInMixedFolder)
                    {
                        id = fallbackName.GetAttributeValue(attribute);
                    }

                    return id;
                }

                if (!string.IsNullOrEmpty(item.Path))
                {
                    // Check for IMDb id - we use full media path, as we can assume that this will match in any use case (whether  id in parent dir or in file name)
                    var imdbid = item.Path.AsSpan().GetAttributeValue("imdbid");
                    item.TrySetProviderId(MetadataProvider.Imdb, imdbid);
                }
            }
        }

        private bool IsInvalid(Folder parent, CollectionType? collectionType)
        {
            if (parent is not null)
            {
                if (parent.IsRoot)
                {
                    return true;
                }
            }

            if (collectionType is null)
            {
                return false;
            }

            return !_validCollectionTypes.Contains(collectionType.Value);
        }

        private readonly record struct ResolvedVideosContext(Folder Parent, List<FileSystemMetadata> Files, bool ParseName);

        private readonly record struct VideoResolveOptions(bool SupportMultiEditions, CollectionType? CollectionType, bool ParseName);
    }
}
