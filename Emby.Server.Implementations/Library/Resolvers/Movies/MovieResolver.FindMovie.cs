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
    public partial class MovieResolver
    {
        /// <summary>
        /// Finds a movie based on a child file system entries.
        /// </summary>
        /// <returns>Movie.</returns>
        private T FindMovie<T>(ItemResolveArgs args, MovieSource source, IDirectoryService directoryService, MovieNaming naming)
            where T : Video, new()
        {
            var multiDiscFolders = new List<FileSystemMetadata>();

            var libraryOptions = args.LibraryOptions;
            var supportPhotos = naming.CollectionType == CollectionType.homevideos && libraryOptions.EnablePhotos;
            var photos = new List<FileSystemMetadata>();

            var search = new RipSearch(source.Path, source.FileSystemEntries, directoryService, supportPhotos, multiDiscFolders, photos);
            var rip = SearchForRip<T>(search);
            if (rip.Returned)
            {
                return rip.Value;
            }

            // TODO: Allow GetMultiDiscMovie in here
            const bool SupportsMultiVersion = true;

            var result = ResolveVideos<T>(source.Parent, source.FileSystemEntries, new VideoResolveOptions(SupportsMultiVersion, naming.CollectionType, naming.ParseName)) ??
                new MultiItemResolverResult();

            var isPhotosCollection = IsHomeVideosOrPhotos(naming.CollectionType);
            if (!isPhotosCollection && result.Items.Count == 1)
            {
                return GetSingleResolvedMovie<T>(result, photos, multiDiscFolders, naming.CollectionType);
            }
            else if (result.Items.Count == 0 && multiDiscFolders.Count > 0)
            {
                return GetMultiDiscMovie<T>(multiDiscFolders, directoryService);
            }

            return null;
        }

        private FolderRipExit<T> SearchForRip<T>(RipSearch search)
            where T : Video, new()
        {
            // Search for a folder rip
            foreach (var child in search.FileSystemEntries)
            {
                var filename = child.Name;

                if (child.IsDirectory)
                {
                    var exit = ResolveFolderRip<T>(child, search.Path, search.DirectoryService, search.MultiDiscFolders);
                    if (exit.Returned)
                    {
                        return new FolderRipExit<T>(true, exit.Value);
                    }
                }
                else if (IsDvdFile(filename))
                {
                    var movie = new T
                    {
                        Path = search.Path,
                        VideoType = VideoType.Dvd
                    };
                    Set3DFormat(movie);
                    return new FolderRipExit<T>(true, movie);
                }
                else if (search.SupportPhotos && PhotoResolver.IsImageFile(child.FullName, _imageProcessor))
                {
                    search.Photos.Add(child);
                }
            }

            return new FolderRipExit<T>(false, default);
        }

        private static T GetSingleResolvedMovie<T>(MultiItemResolverResult result, List<FileSystemMetadata> photos, List<FileSystemMetadata> multiDiscFolders, CollectionType? collectionType)
            where T : Video, new()
        {
            var videoPath = result.Items[0].Path;
            var hasPhotos = photos.Any(i => !PhotoResolver.IsOwnedByResolvedMedia(videoPath, i.Name));
            var hasOtherSubfolders = multiDiscFolders.Count > 0;

            if (!hasPhotos && !hasOtherSubfolders)
            {
                var movie = (T)result.Items[0];
                movie.IsInMixedFolder = false;
                if (collectionType == CollectionType.movies || collectionType is null)
                {
                    movie.Name = Path.GetFileName(movie.ContainingFolderPath);
                }

                return movie;
            }

            return null;
        }

        private FolderRipExit<T> ResolveFolderRip<T>(FileSystemMetadata child, string path, IDirectoryService directoryService, List<FileSystemMetadata> multiDiscFolders)
            where T : Video, new()
        {
            var filename = child.Name;

            if (NamingOptions.AllExtrasTypesFolderNames.ContainsKey(filename))
            {
                return new FolderRipExit<T>(false, default);
            }

            if (IsDvdDirectory(child.FullName, filename, directoryService))
            {
                var movie = new T
                {
                    Path = path,
                    VideoType = VideoType.Dvd
                };
                Set3DFormat(movie);
                return new FolderRipExit<T>(true, movie);
            }

            if (IsBluRayDirectory(filename))
            {
                var movie = new T
                {
                    Path = path,
                    VideoType = VideoType.BluRay
                };
                Set3DFormat(movie);
                return new FolderRipExit<T>(true, movie);
            }

            multiDiscFolders.Add(child);
            return new FolderRipExit<T>(false, default);
        }

        /// <summary>
        /// Gets the multi disc movie.
        /// </summary>
        /// <param name="multiDiscFolders">The folders.</param>
        /// <param name="directoryService">The directory service.</param>
        /// <returns>``0.</returns>
        private T GetMultiDiscMovie<T>(List<FileSystemMetadata> multiDiscFolders, IDirectoryService directoryService)
               where T : Video, new()
        {
            var videoTypes = new List<VideoType>();

            var folderPaths = multiDiscFolders.Select(i => i.FullName).Where(i =>
            {
                var subFileEntries = directoryService.GetFileSystemEntries(i);

                var subfolders = subFileEntries
                    .Where(e => e.IsDirectory)
                    .ToList();

                if (subfolders.Any(s => IsDvdDirectory(s.FullName, s.Name, directoryService)))
                {
                    videoTypes.Add(VideoType.Dvd);
                    return true;
                }

                if (subfolders.Any(s => IsBluRayDirectory(s.Name)))
                {
                    videoTypes.Add(VideoType.BluRay);
                    return true;
                }

                var subFiles = subFileEntries
                 .Where(e => !e.IsDirectory)
                 .Select(d => d.Name);

                if (subFiles.Any(IsDvdFile))
                {
                    videoTypes.Add(VideoType.Dvd);
                    return true;
                }

                return false;
            }).Order().ToList();

            // If different video types were found, don't allow this
            if (videoTypes.Distinct().Count() > 1)
            {
                return null;
            }

            if (folderPaths.Count == 0)
            {
                return null;
            }

            var result = StackResolver.ResolveDirectories(folderPaths, NamingOptions).ToList();

            if (result.Count != 1)
            {
                return null;
            }

            int additionalPartsLen = folderPaths.Count - 1;
            var additionalParts = new string[additionalPartsLen];
            folderPaths.CopyTo(1, additionalParts, 0, additionalPartsLen);

            var returnVideo = new T
            {
                Path = folderPaths[0],
                AdditionalParts = additionalParts,
                VideoType = videoTypes[0],
                Name = result[0].Name
            };

            SetIsoType(returnVideo);

            return returnVideo;
        }

        private readonly record struct FolderRipExit<T>(bool Returned, T Value);

        private readonly record struct MovieSource(string Path, Folder Parent, List<FileSystemMetadata> FileSystemEntries);

        private readonly record struct MovieNaming(CollectionType? CollectionType, bool ParseName);

        private readonly record struct RipSearch(string Path, List<FileSystemMetadata> FileSystemEntries, IDirectoryService DirectoryService, bool SupportPhotos, List<FileSystemMetadata> MultiDiscFolders, List<FileSystemMetadata> Photos);
    }
}
