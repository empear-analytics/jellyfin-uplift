using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Jellyfin.Extensions;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;

namespace MediaBrowser.LocalMetadata.Images
{
    /// <summary>
    /// Local image provider.
    /// </summary>
    public class LocalImageProvider : ILocalImageProvider, IHasOrder
    {
        private static readonly string[] _commonImageFileNames =
        {
            "poster",
            "folder",
            "cover",
            "default"
        };

        private static readonly string[] _musicImageFileNames =
        {
            "folder",
            "poster",
            "cover",
            "jacket",
            "default",
            "albumart"
        };

        private static readonly string[] _personImageFileNames =
        {
            "folder",
            "poster"
        };

        private static readonly string[] _seriesImageFileNames =
        {
            "poster",
            "folder",
            "cover",
            "default",
            "show"
        };

        private static readonly string[] _videoImageFileNames =
        {
            "poster",
            "folder",
            "cover",
            "default",
            "movie"
        };

        private readonly IFileSystem _fileSystem;

        /// <summary>
        /// Initializes a new instance of the <see cref="LocalImageProvider"/> class.
        /// </summary>
        /// <param name="fileSystem">Instance of the <see cref="IFileSystem"/> interface.</param>
        public LocalImageProvider(IFileSystem fileSystem)
        {
            _fileSystem = fileSystem;
        }

        /// <inheritdoc />
        public string Name => "Local Images";

        /// <inheritdoc />
        public int Order => 0;

        /// <inheritdoc />
        public bool Supports(BaseItem item)
        {
            if (item.SupportsLocalMetadata)
            {
                // Episode has its own provider
                if (IsItemWithOwnImageProvider(item))
                {
                    return false;
                }

                return true;
            }

            return SupportsVirtualSeason(item);
        }

        private static bool SupportsVirtualSeason(BaseItem item)
        {
            if (item.LocationType == LocationType.Virtual)
            {
                var season = item as Season;
                var series = season?.Series;
                if (series is not null && series.IsFileProtocol)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsItemWithOwnImageProvider(BaseItem item)
        {
            return item is Episode || (item is Audio && item is not AudioBook) || item is Photo;
        }

        private static IEnumerable<FileSystemMetadata> GetFiles(BaseItem item, bool includeDirectories, IDirectoryService directoryService)
        {
            if (!item.IsFileProtocol)
            {
                return Enumerable.Empty<FileSystemMetadata>();
            }

            var path = item.ContainingFolderPath;

            // Exit if the cache dir does not exist, alternative solution is to create it, but that's a lot of empty dirs...
            if (!Directory.Exists(path))
            {
                return Enumerable.Empty<FileSystemMetadata>();
            }

            return directoryService.GetFileSystemEntries(path)
                .Where(i =>
                    (includeDirectories && i.IsDirectory)
                    || BaseItem.SupportedImageExtensions.Contains(i.Extension, StringComparison.OrdinalIgnoreCase))
                .OrderBy(i => Array.IndexOf(BaseItem.SupportedImageExtensions, i.Extension ?? string.Empty));
        }

        /// <inheritdoc />
        public IEnumerable<LocalImageInfo> GetImages(BaseItem item, IDirectoryService directoryService)
        {
            var files = GetFiles(item, true, directoryService).ToList();

            var list = new List<LocalImageInfo>();

            PopulateImages(item, list, files, true, directoryService);

            return list;
        }

        /// <summary>
        /// Get images for item.
        /// </summary>
        /// <param name="item">The item.</param>
        /// <param name="path">The images path.</param>
        /// <param name="directoryService">Instance of the <see cref="IDirectoryService"/> interface.</param>
        /// <returns>The local image info.</returns>
        public IEnumerable<LocalImageInfo> GetImages(BaseItem item, string path, IDirectoryService directoryService)
        {
            return GetImages(item, new[] { path }, directoryService);
        }

        /// <summary>
        /// Get images for item from multiple paths.
        /// </summary>
        /// <param name="item">The item.</param>
        /// <param name="paths">The image paths.</param>
        /// <param name="directoryService">Instance of the <see cref="IDirectoryService"/> interface.</param>
        /// <returns>The local image info.</returns>
        public IEnumerable<LocalImageInfo> GetImages(BaseItem item, IEnumerable<string> paths, IDirectoryService directoryService)
        {
            IEnumerable<FileSystemMetadata> files = paths.SelectMany(i => _fileSystem.GetFiles(i, BaseItem.SupportedImageExtensions, true, false));

            files = files
                .OrderBy(i => Array.IndexOf(BaseItem.SupportedImageExtensions, i.Extension ?? string.Empty));

            var list = new List<LocalImageInfo>();

            PopulateImages(item, list, files.ToList(), false, directoryService);

            return list;
        }

        private void PopulateImages(BaseItem item, List<LocalImageInfo> images, List<FileSystemMetadata> files, bool supportParentSeriesFiles, IDirectoryService directoryService)
        {
            PopulateSeasonImagesIfSupported(item, images, supportParentSeriesFiles, directoryService);

            var imagePrefix = item.FileNameWithoutExtension + "-";
            var isInMixedFolder = item.IsInMixedFolder;

            PopulatePrimaryImages(item, images, files, imagePrefix, isInMixedFolder);

            var added = false;
            var isEpisode = item is Episode;
            var isSong = item.GetType() == typeof(Audio);
            var isPerson = item is Person;

            var imageContext = new ImageFolderContext(files, images, imagePrefix, isInMixedFolder);

            // Logo
            if (IsStandaloneArtworkItem(isEpisode, isSong, isPerson))
            {
                added = AddImage(files, images, "logo", imagePrefix, isInMixedFolder, ImageType.Logo);
                if (!added)
                {
                    AddImage(files, images, "clearlogo", imagePrefix, isInMixedFolder, ImageType.Logo);
                }
            }

            // Art
            if (IsStandaloneArtworkItem(isEpisode, isSong, isPerson))
            {
                AddImage(files, images, "clearart", imagePrefix, isInMixedFolder, ImageType.Art);
            }

            AddDiscImages(item, imageContext);

            // Banner
            if (IsStandaloneArtworkItem(isEpisode, isSong, isPerson))
            {
                AddImage(files, images, "banner", imagePrefix, isInMixedFolder, ImageType.Banner);
            }

            AddThumbImages(imageContext, isEpisode, isSong, isPerson);

            if (IsStandaloneArtworkItem(isEpisode, isSong, isPerson))
            {
                PopulateBackdrops(item, images, files, imagePrefix, isInMixedFolder);
            }
        }

        private void PopulateSeasonImagesIfSupported(BaseItem item, List<LocalImageInfo> images, bool supportParentSeriesFiles, IDirectoryService directoryService)
        {
            if (supportParentSeriesFiles)
            {
                if (item is Season season)
                {
                    PopulateSeasonImagesFromSeriesFolder(season, images, directoryService);
                }
            }
        }

        private static bool IsStandaloneArtworkItem(bool isEpisode, bool isSong, bool isPerson)
        {
            return !isEpisode && !isSong && !isPerson;
        }

        private void AddThumbImages(ImageFolderContext context, bool isEpisode, bool isSong, bool isPerson)
        {
            bool added;

            // Thumb
            if (IsStandaloneArtworkItem(isEpisode, isSong, isPerson))
            {
                added = AddImage(context.Files, context.Images, "landscape", context.ImagePrefix, context.IsInMixedFolder, ImageType.Thumb);
                if (!added)
                {
                    AddImage(context.Files, context.Images, "thumb", context.ImagePrefix, context.IsInMixedFolder, ImageType.Thumb);
                }
            }
        }

        private void AddDiscImages(BaseItem item, ImageFolderContext context)
        {
            bool added;

            // For music albums, prefer cdart before disc
            if (item is MusicAlbum)
            {
                added = AddImage(context.Files, context.Images, "cdart", context.ImagePrefix, context.IsInMixedFolder, ImageType.Disc);

                if (!added)
                {
                    AddImage(context.Files, context.Images, "disc", context.ImagePrefix, context.IsInMixedFolder, ImageType.Disc);
                }
            }
            else
            {
                AddVideoDiscImages(item, context);
            }
        }

        private void AddVideoDiscImages(BaseItem item, ImageFolderContext context)
        {
            bool added;

            if (item is Video || item is BoxSet)
            {
                added = AddImage(context.Files, context.Images, "disc", context.ImagePrefix, context.IsInMixedFolder, ImageType.Disc);

                if (!added)
                {
                    added = AddImage(context.Files, context.Images, "cdart", context.ImagePrefix, context.IsInMixedFolder, ImageType.Disc);
                }

                if (!added)
                {
                    AddImage(context.Files, context.Images, "discart", context.ImagePrefix, context.IsInMixedFolder, ImageType.Disc);
                }
            }
        }

        private void PopulatePrimaryImages(BaseItem item, List<LocalImageInfo> images, List<FileSystemMetadata> files, string imagePrefix, bool isInMixedFolder)
        {
            var imageFileNames = GetPrimaryImageFileNames(item);

            if (AddFileNamePrimaryImage(item, files, images))
            {
                return;
            }

            if (AddPrefixedPrimaryImage(imageFileNames, files, images, imagePrefix))
            {
                return;
            }

            if (!isInMixedFolder)
            {
                foreach (var name in imageFileNames)
                {
                    if (AddImage(files, images, name, ImageType.Primary))
                    {
                        return;
                    }
                }
            }
        }

        private static bool AddFileNamePrimaryImage(BaseItem item, List<FileSystemMetadata> files, List<LocalImageInfo> images)
        {
            var fileNameWithoutExtension = item.FileNameWithoutExtension;
            if (!string.IsNullOrEmpty(fileNameWithoutExtension))
            {
                if (AddImage(files, images, fileNameWithoutExtension, ImageType.Primary))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool AddPrefixedPrimaryImage(string[] imageFileNames, List<FileSystemMetadata> files, List<LocalImageInfo> images, string imagePrefix)
        {
            foreach (var name in imageFileNames)
            {
                if (AddImage(files, images, name, ImageType.Primary, imagePrefix))
                {
                    return true;
                }
            }

            return false;
        }

        private static string[] GetPrimaryImageFileNames(BaseItem item)
        {
            string[] imageFileNames;

            if (IsMusicOrPhotoAlbumItem(item))
            {
                // these prefer folder
                imageFileNames = _musicImageFileNames;
            }
            else if (item is Person)
            {
                // these prefer folder
                imageFileNames = _personImageFileNames;
            }
            else if (item is Series)
            {
                imageFileNames = _seriesImageFileNames;
            }
            else if (IsNonEpisodeVideo(item))
            {
                imageFileNames = _videoImageFileNames;
            }
            else
            {
                imageFileNames = _commonImageFileNames;
            }

            return imageFileNames;
        }

        private static bool IsMusicOrPhotoAlbumItem(BaseItem item)
        {
            return item is MusicAlbum || item is MusicArtist || item is PhotoAlbum;
        }

        private static bool IsNonEpisodeVideo(BaseItem item)
        {
            return item is Video && item is not Episode;
        }

        private void PopulateBackdrops(BaseItem item, List<LocalImageInfo> images, List<FileSystemMetadata> files, string imagePrefix, bool isInMixedFolder)
        {
            if (!string.IsNullOrEmpty(item.Path))
            {
                var name = item.FileNameWithoutExtension;

                if (!string.IsNullOrEmpty(name))
                {
                    AddImage(files, images, name + "-fanart", ImageType.Backdrop, imagePrefix);

                    // Support without the prefix if it's in its own folder
                    if (!isInMixedFolder)
                    {
                        AddImage(files, images, name + "-fanart", ImageType.Backdrop);
                    }
                }
            }

            PopulateBackdrops(new BackdropSearch(images, files, imagePrefix, "fanart", "fanart-", isInMixedFolder, ImageType.Backdrop));
            PopulateBackdrops(new BackdropSearch(images, files, imagePrefix, "background", "background-", isInMixedFolder, ImageType.Backdrop));
            PopulateBackdrops(new BackdropSearch(images, files, imagePrefix, "art", "art-", isInMixedFolder, ImageType.Backdrop));

            var extraFanartFolder = files
                .FirstOrDefault(i => string.Equals(i.Name, "extrafanart", StringComparison.OrdinalIgnoreCase));

            if (extraFanartFolder is not null)
            {
                PopulateBackdropsFromExtraFanart(extraFanartFolder.FullName, images);
            }

            PopulateBackdrops(new BackdropSearch(images, files, imagePrefix, "backdrop", "backdrop", isInMixedFolder, ImageType.Backdrop));
        }

        private void PopulateBackdropsFromExtraFanart(string path, List<LocalImageInfo> images)
        {
            var imageFiles = _fileSystem.GetFiles(path, BaseItem.SupportedImageExtensions, false, false);

            images.AddRange(imageFiles.Where(i => i.Length > 0).Select(i => new LocalImageInfo
            {
                FileInfo = i,
                Type = ImageType.Backdrop
            }));
        }

        private void PopulateBackdrops(BackdropSearch search)
        {
            AddImage(search.Files, search.Images, search.ImagePrefix + search.FirstFileName, search.Type);

            var unfound = 0;
            for (var i = 1; i <= 20; i++)
            {
                // Screenshot Image
                var found = AddImage(search.Files, search.Images, search.ImagePrefix + search.SubsequentFileNamePrefix + i, search.Type);

                if (!found)
                {
                    unfound++;

                    if (unfound >= 3)
                    {
                        break;
                    }
                }
            }

            AddUnprefixedBackdrops(search);
        }

        private void AddUnprefixedBackdrops(BackdropSearch search)
        {
            // Support without the prefix
            if (search.IsInMixedFolder)
            {
                return;
            }

            AddImage(search.Files, search.Images, search.FirstFileName, search.Type);

            var unfound = 0;
            for (var i = 1; i <= 20; i++)
            {
                // Screenshot Image
                var found = AddImage(search.Files, search.Images, search.SubsequentFileNamePrefix + i, search.Type);

                if (!found)
                {
                    unfound++;

                    if (unfound >= 3)
                    {
                        break;
                    }
                }
            }
        }

        private void PopulateSeasonImagesFromSeriesFolder(Season season, List<LocalImageInfo> images, IDirectoryService directoryService)
        {
            var seasonNumber = season.IndexNumber;

            var series = season.Series;
            if (!seasonNumber.HasValue || !series.IsFileProtocol)
            {
                return;
            }

            var seriesFiles = GetFiles(series, false, directoryService).ToList();

            // Try using the season name
            var prefix = season.Name.Replace(" ", string.Empty, StringComparison.Ordinal).ToLowerInvariant();

            var filenamePrefixes = new List<string> { prefix };

            var seasonMarker = seasonNumber.Value == 0
                                   ? "-specials"
                                   : seasonNumber.Value.ToString("00", CultureInfo.InvariantCulture);

            // Get this one directly from the file system since we have to go up a level
            if (!string.Equals(prefix, seasonMarker, StringComparison.OrdinalIgnoreCase))
            {
                filenamePrefixes.Add("season" + seasonMarker);
            }

            foreach (var filename in filenamePrefixes)
            {
                AddImage(seriesFiles, images, filename + "-poster", ImageType.Primary);
                AddImage(seriesFiles, images, filename + "-fanart", ImageType.Backdrop);
                AddImage(seriesFiles, images, filename + "-banner", ImageType.Banner);
                AddImage(seriesFiles, images, filename + "-landscape", ImageType.Thumb);
            }
        }

        private bool AddImage(List<FileSystemMetadata> files, List<LocalImageInfo> images, string name, string imagePrefix, bool isInMixedFolder, ImageType type)
        {
            var added = AddImage(files, images, name, type, imagePrefix);

            if (!isInMixedFolder)
            {
                if (AddImage(files, images, name, type))
                {
                    added = true;
                }
            }

            return added;
        }

        private static bool AddImage(IReadOnlyList<FileSystemMetadata> files, List<LocalImageInfo> images, string name, ImageType type, string? prefix = null)
        {
            var image = GetImage(files, name, prefix);

            if (image is null)
            {
                return false;
            }

            images.Add(new LocalImageInfo
            {
                FileInfo = image,
                Type = type
            });

            return true;
        }

        private static FileSystemMetadata? GetImage(IReadOnlyList<FileSystemMetadata> files, string name, string? prefix = null)
        {
            var fileNameLength = name.Length + (prefix?.Length ?? 0);
            for (var i = 0; i < files.Count; i++)
            {
                var file = files[i];
                if (IsDirectoryOrEmptyFile(file))
                {
                    continue;
                }

                var fileName = Path.GetFileNameWithoutExtension(file.FullName.AsSpan());
                if (IsMatchingImageFileName(fileName, fileNameLength, prefix, name))
                {
                    return file;
                }
            }

            return null;
        }

        private static bool IsDirectoryOrEmptyFile(FileSystemMetadata file)
        {
            return file.IsDirectory || file.Length <= 0;
        }

        private static bool IsMatchingImageFileName(ReadOnlySpan<char> fileName, int fileNameLength, string? prefix, string name)
        {
            return fileName.Length == fileNameLength
                && fileName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                && fileName.EndsWith(name, StringComparison.OrdinalIgnoreCase);
        }

        private readonly record struct ImageFolderContext(List<FileSystemMetadata> Files, List<LocalImageInfo> Images, string ImagePrefix, bool IsInMixedFolder);

        private readonly record struct BackdropSearch(List<LocalImageInfo> Images, List<FileSystemMetadata> Files, string ImagePrefix, string FirstFileName, string SubsequentFileNamePrefix, bool IsInMixedFolder, ImageType Type);
    }
}
