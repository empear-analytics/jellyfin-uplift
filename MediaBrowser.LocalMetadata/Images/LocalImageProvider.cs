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

            PopulateImages(item, list, files, new SeriesFolderLookup(true, directoryService));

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

            PopulateImages(item, list, files.ToList(), new SeriesFolderLookup(false, directoryService));

            return list;
        }

        private void PopulateImages(BaseItem item, List<LocalImageInfo> images, List<FileSystemMetadata> files, SeriesFolderLookup seriesLookup)
        {
            PopulateSeasonImagesIfSupported(item, images, seriesLookup);

            var imagePrefix = item.FileNameWithoutExtension + "-";
            var isInMixedFolder = item.IsInMixedFolder;

            PopulatePrimaryImages(item, new ImageFolderContext(images, files, imagePrefix, isInMixedFolder));

            var isEpisode = item is Episode;
            var isSong = item.GetType() == typeof(Audio);
            var isPerson = item is Person;

            var imageContext = new ImageFolderContext(images, files, imagePrefix, isInMixedFolder);

            // Logo
            if (IsStandaloneArtworkItem(isEpisode, isSong, isPerson))
            {
                AddFirstOfTwoImages(imageContext, "logo", "clearlogo", ImageType.Logo);
            }

            // Art
            if (IsStandaloneArtworkItem(isEpisode, isSong, isPerson))
            {
                AddImage(new NamedImageFolder(files, images, "clearart", imagePrefix, isInMixedFolder), ImageType.Art);
            }

            AddDiscImages(item, imageContext);

            // Banner
            if (IsStandaloneArtworkItem(isEpisode, isSong, isPerson))
            {
                AddImage(new NamedImageFolder(files, images, "banner", imagePrefix, isInMixedFolder), ImageType.Banner);
            }

            AddThumbImages(imageContext, isEpisode, isSong, isPerson);

            if (IsStandaloneArtworkItem(isEpisode, isSong, isPerson))
            {
                PopulateBackdrops(item, imageContext);
            }
        }

        private void PopulateSeasonImagesIfSupported(BaseItem item, List<LocalImageInfo> images, SeriesFolderLookup seriesLookup)
        {
            if (seriesLookup.SupportParentSeriesFiles)
            {
                if (item is Season season)
                {
                    PopulateSeasonImagesFromSeriesFolder(season, images, seriesLookup.DirectoryService);
                }
            }
        }

        private static bool IsStandaloneArtworkItem(bool isEpisode, bool isSong, bool isPerson)
        {
            return !isEpisode && !isSong && !isPerson;
        }

        private void AddThumbImages(ImageFolderContext context, bool isEpisode, bool isSong, bool isPerson)
        {
            // Thumb
            if (IsStandaloneArtworkItem(isEpisode, isSong, isPerson))
            {
                AddFirstOfTwoImages(context, "landscape", "thumb", ImageType.Thumb);
            }
        }

        private void AddFirstOfTwoImages(ImageFolderContext context, string firstName, string secondName, ImageType type)
        {
            var added = AddImage(new NamedImageFolder(context.Files, context.Images, firstName, context.ImagePrefix, context.IsInMixedFolder), type);
            if (!added)
            {
                AddImage(new NamedImageFolder(context.Files, context.Images, secondName, context.ImagePrefix, context.IsInMixedFolder), type);
            }
        }

        private void AddDiscImages(BaseItem item, ImageFolderContext context)
        {
            // For music albums, prefer cdart before disc
            if (item is MusicAlbum)
            {
                AddFirstOfTwoImages(context, "cdart", "disc", ImageType.Disc);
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
                added = AddImage(new NamedImageFolder(context.Files, context.Images, "disc", context.ImagePrefix, context.IsInMixedFolder), ImageType.Disc);

                if (!added)
                {
                    added = AddImage(new NamedImageFolder(context.Files, context.Images, "cdart", context.ImagePrefix, context.IsInMixedFolder), ImageType.Disc);
                }

                if (!added)
                {
                    AddImage(new NamedImageFolder(context.Files, context.Images, "discart", context.ImagePrefix, context.IsInMixedFolder), ImageType.Disc);
                }
            }
        }

        private void PopulatePrimaryImages(BaseItem item, ImageFolderContext context)
        {
            var imageFileNames = GetPrimaryImageFileNames(item);

            if (AddFileNamePrimaryImage(item, context.Files, context.Images))
            {
                return;
            }

            if (AddPrefixedPrimaryImage(imageFileNames, context.Files, context.Images, context.ImagePrefix))
            {
                return;
            }

            if (!context.IsInMixedFolder)
            {
                foreach (var name in imageFileNames)
                {
                    if (AddImage(new ImageLookup(context.Files, context.Images, name, ImageType.Primary)))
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
                if (AddImage(new ImageLookup(files, images, fileNameWithoutExtension, ImageType.Primary)))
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
                if (AddImage(new ImageLookup(files, images, name, ImageType.Primary), imagePrefix))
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

        private void PopulateBackdrops(BaseItem item, ImageFolderContext context)
        {
            if (!string.IsNullOrEmpty(item.Path))
            {
                var name = item.FileNameWithoutExtension;

                if (!string.IsNullOrEmpty(name))
                {
                    AddImage(new ImageLookup(context.Files, context.Images, name + "-fanart", ImageType.Backdrop), context.ImagePrefix);

                    // Support without the prefix if it's in its own folder
                    if (!context.IsInMixedFolder)
                    {
                        AddImage(new ImageLookup(context.Files, context.Images, name + "-fanart", ImageType.Backdrop));
                    }
                }
            }

            PopulateBackdrops(new BackdropSearch(context.Images, context.Files, context.ImagePrefix, "fanart", "fanart-", context.IsInMixedFolder, ImageType.Backdrop));
            PopulateBackdrops(new BackdropSearch(context.Images, context.Files, context.ImagePrefix, "background", "background-", context.IsInMixedFolder, ImageType.Backdrop));
            PopulateBackdrops(new BackdropSearch(context.Images, context.Files, context.ImagePrefix, "art", "art-", context.IsInMixedFolder, ImageType.Backdrop));

            var extraFanartFolder = context.Files
                .FirstOrDefault(i => string.Equals(i.Name, "extrafanart", StringComparison.OrdinalIgnoreCase));

            if (extraFanartFolder is not null)
            {
                PopulateBackdropsFromExtraFanart(extraFanartFolder.FullName, context.Images);
            }

            PopulateBackdrops(new BackdropSearch(context.Images, context.Files, context.ImagePrefix, "backdrop", "backdrop", context.IsInMixedFolder, ImageType.Backdrop));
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
            AddImage(new ImageLookup(search.Files, search.Images, search.ImagePrefix + search.FirstFileName, search.Type));

            var unfound = 0;
            for (var i = 1; i <= 20; i++)
            {
                // Screenshot Image
                var found = AddImage(new ImageLookup(search.Files, search.Images, search.ImagePrefix + search.SubsequentFileNamePrefix + i, search.Type));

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

            AddImage(new ImageLookup(search.Files, search.Images, search.FirstFileName, search.Type));

            var unfound = 0;
            for (var i = 1; i <= 20; i++)
            {
                // Screenshot Image
                var found = AddImage(new ImageLookup(search.Files, search.Images, search.SubsequentFileNamePrefix + i, search.Type));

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
                AddImage(new ImageLookup(seriesFiles, images, filename + "-poster", ImageType.Primary));
                AddImage(new ImageLookup(seriesFiles, images, filename + "-fanart", ImageType.Backdrop));
                AddImage(new ImageLookup(seriesFiles, images, filename + "-banner", ImageType.Banner));
                AddImage(new ImageLookup(seriesFiles, images, filename + "-landscape", ImageType.Thumb));
            }
        }

        private bool AddImage(NamedImageFolder folder, ImageType type)
        {
            var added = AddImage(new ImageLookup(folder.Files, folder.Images, folder.Name, type), folder.ImagePrefix);

            if (!folder.IsInMixedFolder)
            {
                if (AddImage(new ImageLookup(folder.Files, folder.Images, folder.Name, type)))
                {
                    added = true;
                }
            }

            return added;
        }

        private static bool AddImage(ImageLookup lookup, string? prefix = null)
        {
            var image = GetImage(lookup.Files, lookup.Name, prefix);

            if (image is null)
            {
                return false;
            }

            lookup.Images.Add(new LocalImageInfo
            {
                FileInfo = image,
                Type = lookup.Type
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

        private readonly record struct ImageFolderContext(List<LocalImageInfo> Images, List<FileSystemMetadata> Files, string ImagePrefix, bool IsInMixedFolder);

        private readonly record struct SeriesFolderLookup(bool SupportParentSeriesFiles, IDirectoryService DirectoryService);

        private readonly record struct NamedImageFolder(List<FileSystemMetadata> Files, List<LocalImageInfo> Images, string Name, string ImagePrefix, bool IsInMixedFolder);

        private readonly record struct ImageLookup(IReadOnlyList<FileSystemMetadata> Files, List<LocalImageInfo> Images, string Name, ImageType Type);

        private readonly record struct BackdropSearch(List<LocalImageInfo> Images, List<FileSystemMetadata> Files, string ImagePrefix, string FirstFileName, string SubsequentFileNamePrefix, bool IsInMixedFolder, ImageType Type);
    }
}
