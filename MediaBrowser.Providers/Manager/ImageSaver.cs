#nullable disable

#pragma warning disable CS1591

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Extensions;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.IO;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Net;
using Microsoft.Extensions.Logging;
using Episode = MediaBrowser.Controller.Entities.TV.Episode;
using MusicAlbum = MediaBrowser.Controller.Entities.Audio.MusicAlbum;
using Person = MediaBrowser.Controller.Entities.Person;
using Season = MediaBrowser.Controller.Entities.TV.Season;
using Series = MediaBrowser.Controller.Entities.TV.Series;

namespace MediaBrowser.Providers.Manager
{
    /// <summary>
    /// Class ImageSaver.
    /// </summary>
    public class ImageSaver
    {
        /// <summary>
        /// The _config.
        /// </summary>
        private readonly IServerConfigurationManager _config;

        /// <summary>
        /// The _directory watchers.
        /// </summary>
        private readonly ILibraryMonitor _libraryMonitor;
        private readonly IFileSystem _fileSystem;
        private readonly ILogger _logger;

        /// <summary>
        /// Initializes a new instance of the <see cref="ImageSaver" /> class.
        /// </summary>
        /// <param name="config">The config.</param>
        /// <param name="libraryMonitor">The directory watchers.</param>
        /// <param name="fileSystem">The file system.</param>
        /// <param name="logger">The logger.</param>
        public ImageSaver(IServerConfigurationManager config, ILibraryMonitor libraryMonitor, IFileSystem fileSystem, ILogger logger)
        {
            _config = config;
            _libraryMonitor = libraryMonitor;
            _fileSystem = fileSystem;
            _logger = logger;
        }

        private bool EnableExtraThumbsDuplication
        {
            get
            {
                var config = _config.GetConfiguration<XbmcMetadataOptions>("xbmcmetadata");

                return config.EnableExtraThumbsDuplication;
            }
        }

        /// <summary>
        /// Saves the image.
        /// </summary>
        /// <param name="item">The item.</param>
        /// <param name="source">The source.</param>
        /// <param name="mimeType">Type of the MIME.</param>
        /// <param name="target">The image type, the index of the image and the cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="ArgumentNullException">mimeType.</exception>
        public Task SaveImage(BaseItem item, Stream source, string mimeType, ImageSaveTarget target)
        {
            return SaveImage(item, source, mimeType, new ImageSaveOptions(target.Type, target.ImageIndex, null, target.CancellationToken));
        }

        public async Task SaveImage(BaseItem item, Stream source, string mimeType, ImageSaveOptions options)
        {
            var imageIndex = options.ImageIndex;
            ArgumentException.ThrowIfNullOrEmpty(mimeType);

            var saveLocally = GetSaveLocally(item, options.Type, options.SaveLocallyWithMedia);

            if (!imageIndex.HasValue && item.AllowsMultipleImages(options.Type))
            {
                imageIndex = item.GetImages(options.Type).Count();
            }

            var index = imageIndex ?? 0;

            var paths = GetSavePaths(new ImageSlot(item, options.Type, imageIndex), new SaveRequest(mimeType, saveLocally));

            string[] retryPaths = [];
            if (saveLocally)
            {
                retryPaths = GetSavePaths(new ImageSlot(item, options.Type, imageIndex), new SaveRequest(mimeType, false));
            }

            source = await GetSeekableSourceAsync(source, paths, options.CancellationToken).ConfigureAwait(false);

            var currentImage = GetCurrentImage(item, options.Type, index);
            var currentImageIsLocalFile = currentImage is not null && currentImage.IsLocalFile;
            var currentImagePath = currentImage?.Path;

            var savedPaths = await SaveImageToLocationsAsync(source, new SavePathSet(paths, retryPaths), options.CancellationToken).ConfigureAwait(false);

            // Set the path into the item
            SetImagePath(item, options.Type, imageIndex, savedPaths[0]);

            // Delete the current path
            if (ShouldDeleteCurrentImage(new CurrentImageFile(currentImageIsLocalFile, currentImagePath), savedPaths, saveLocally))
            {
                DeleteCurrentImage(item, currentImagePath);
            }
        }

        public async Task SaveImage(Stream source, string path)
        {
            await SaveImageToLocation(source, new SaveLocation(path, path), CancellationToken.None).ConfigureAwait(false);
        }

        private static bool GetSaveLocally(BaseItem item, ImageType type, bool? saveLocallyWithMedia)
        {
            var saveLocally = SupportsLocalImageSaving(item);

            if (type != ImageType.Primary && item is Episode)
            {
                saveLocally = false;
            }

            saveLocally = GetSaveLocallyForNonFileItem(item, saveLocally);

            if (saveLocallyWithMedia.HasValue && !saveLocallyWithMedia.Value)
            {
                saveLocally = saveLocallyWithMedia.Value;
            }

            return saveLocally;
        }

        private static bool GetSaveLocallyForNonFileItem(BaseItem item, bool saveLocally)
        {
            if (!item.IsFileProtocol)
            {
                saveLocally = false;

                // If season is virtual under a physical series, save locally
                if (item is Season season)
                {
                    var series = season.Series;

                    if (SavesSeriesMetadataLocally(series))
                    {
                        saveLocally = true;
                    }
                }
            }

            return saveLocally;
        }

        private static async Task<Stream> GetSeekableSourceAsync(Stream source, string[] paths, CancellationToken cancellationToken)
        {
            // If there are more than one output paths, the stream will need to be seekable
            if (paths.Length > 1 && !source.CanSeek)
            {
                var memoryStream = new MemoryStream();
                await using (source.ConfigureAwait(false))
                {
                    await source.CopyToAsync(memoryStream, cancellationToken).ConfigureAwait(false);
                }

                source = memoryStream;
            }

            return source;
        }

        private async Task<List<string>> SaveImageToLocationsAsync(Stream source, SavePathSet pathSet, CancellationToken cancellationToken)
        {
            var savedPaths = new List<string>();

            await using (source.ConfigureAwait(false))
            {
                for (int i = 0; i < pathSet.Paths.Length; i++)
                {
                    if (i != 0)
                    {
                        source.Position = 0;
                    }

                    string retryPath = null;
                    if (pathSet.Paths.Length == pathSet.RetryPaths.Length)
                    {
                        retryPath = pathSet.RetryPaths[i];
                    }

                    var savedPath = await SaveImageToLocation(source, new SaveLocation(pathSet.Paths[i], retryPath), cancellationToken).ConfigureAwait(false);
                    savedPaths.Add(savedPath);
                }
            }

            return savedPaths;
        }

        private void DeleteCurrentImage(BaseItem item, string currentImagePath)
        {
            var currentPath = currentImagePath;

            _logger.LogInformation("Deleting previous image {0}", currentPath);

            _libraryMonitor.ReportFileSystemChangeBeginning(currentPath);

            try
            {
                _fileSystem.DeleteFile(currentPath);

                DeleteEmptyEpisodeMetadataFolder(item, currentPath);
            }
            catch (FileNotFoundException)
            {
            }
            finally
            {
                _libraryMonitor.ReportFileSystemChangeComplete(currentPath, false);
            }
        }

        private void DeleteEmptyEpisodeMetadataFolder(BaseItem item, string currentPath)
        {
            // Remove local episode metadata directory if it exists and is empty
            var directory = Path.GetDirectoryName(currentPath);
            if (item is Episode && directory.Equals("metadata", StringComparison.Ordinal))
            {
                var parentDirectoryPath = Directory.GetParent(currentPath).FullName;
                if (_fileSystem.DirectoryExists(parentDirectoryPath) && !_fileSystem.GetFiles(parentDirectoryPath).Any())
                {
                    try
                    {
                        _logger.LogInformation("Deleting empty local metadata folder {Folder}", parentDirectoryPath);
                        Directory.Delete(parentDirectoryPath);
                    }
                    catch (UnauthorizedAccessException ex)
                    {
                        _logger.LogError(ex, "Error deleting directory {Path}", parentDirectoryPath);
                    }
                    catch (IOException ex)
                    {
                        _logger.LogError(ex, "Error deleting directory {Path}", parentDirectoryPath);
                    }
                }
            }
        }

        private static bool SupportsLocalImageSaving(BaseItem item)
        {
            return item.SupportsLocalMetadata && item.IsSaveLocalMetadataEnabled() && !item.ExtraType.HasValue && (item is AudioBook || item is not Audio);
        }

        private static bool SavesSeriesMetadataLocally(Series series)
        {
            return series is not null && series.SupportsLocalMetadata && series.IsSaveLocalMetadataEnabled();
        }

        private bool ShouldDeleteCurrentImage(CurrentImageFile current, List<string> savedPaths, bool saveLocally)
        {
            return current.CurrentImageIsLocalFile
                && !savedPaths.Contains(current.CurrentImagePath, StringComparison.OrdinalIgnoreCase)
                && (saveLocally || current.CurrentImagePath.Contains(_config.ApplicationPaths.InternalMetadataPath, StringComparison.OrdinalIgnoreCase));
        }

        private async Task<string> SaveImageToLocation(Stream source, SaveLocation location, CancellationToken cancellationToken)
        {
            try
            {
                await SaveImageToLocation(source, location.Path, cancellationToken).ConfigureAwait(false);
                return location.Path;
            }
            catch (UnauthorizedAccessException)
            {
                var retry = !string.IsNullOrWhiteSpace(location.RetryPath) &&
                    !string.Equals(location.Path, location.RetryPath, StringComparison.OrdinalIgnoreCase);

                if (retry)
                {
                    _logger.LogError("UnauthorizedAccessException - Access to path {0} is denied. Will retry saving to {1}", location.Path, location.RetryPath);
                }
                else
                {
                    throw;
                }
            }
            catch (IOException ex)
            {
                var retry = !string.IsNullOrWhiteSpace(location.RetryPath) &&
                    !string.Equals(location.Path, location.RetryPath, StringComparison.OrdinalIgnoreCase);

                if (retry)
                {
                    _logger.LogError(ex, "IOException saving to {0}. Will retry saving to {1}", location.Path, location.RetryPath);
                }
                else
                {
                    throw;
                }
            }

            await SaveImageToLocation(source, location.RetryPath, cancellationToken).ConfigureAwait(false);
            return location.RetryPath;
        }

        /// <summary>
        /// Saves the image to location.
        /// </summary>
        /// <param name="source">The source.</param>
        /// <param name="path">The path.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>Task.</returns>
        private async Task SaveImageToLocation(Stream source, string path, CancellationToken cancellationToken)
        {
            _logger.LogDebug("Saving image to {0}", path);

            var parentFolder = Path.GetDirectoryName(path);

            try
            {
                _libraryMonitor.ReportFileSystemChangeBeginning(path);
                _libraryMonitor.ReportFileSystemChangeBeginning(parentFolder);

                Directory.CreateDirectory(Path.GetDirectoryName(path));

                _fileSystem.SetAttributes(path, false, false);

                var fileStreamOptions = AsyncFile.WriteOptions;
                fileStreamOptions.Mode = FileMode.Create;
                fileStreamOptions.Options = FileOptions.WriteThrough;
                if (source.CanSeek)
                {
                    fileStreamOptions.PreallocationSize = source.Length;
                }

                var fs = new FileStream(path, fileStreamOptions);
                await using (fs.ConfigureAwait(false))
                {
                    await source.CopyToAsync(fs, cancellationToken).ConfigureAwait(false);
                }

                if (_config.Configuration.SaveMetadataHidden)
                {
                    SetHidden(path, true);
                }
            }
            finally
            {
                _libraryMonitor.ReportFileSystemChangeComplete(path, false);
                _libraryMonitor.ReportFileSystemChangeComplete(parentFolder, false);
            }
        }

        private void SetHidden(string path, bool hidden)
        {
            try
            {
                _fileSystem.SetHidden(path, hidden);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error setting hidden attribute on {0}", path);
            }
        }

        /// <summary>
        /// Gets the save paths.
        /// </summary>
        /// <param name="slot">The item, the image type and the index of the image.</param>
        /// <param name="request">The MIME type, and whether to save locally.</param>
        /// <returns>IEnumerable{System.String}.</returns>
        private string[] GetSavePaths(ImageSlot slot, SaveRequest request)
        {
            if (!request.SaveLocally || (_config.Configuration.ImageSavingConvention == ImageSavingConvention.Legacy))
            {
                return new[] { GetStandardSavePath(slot, request) };
            }

            return GetCompatibleSavePaths(slot.Item, slot.Type, slot.ImageIndex, request.MimeType);
        }

        /// <summary>
        /// Gets the current image path.
        /// </summary>
        /// <param name="item">The item.</param>
        /// <param name="type">The type.</param>
        /// <param name="imageIndex">Index of the image.</param>
        /// <returns>System.String.</returns>
        /// <exception cref="ArgumentNullException">
        /// imageIndex
        /// or
        /// imageIndex.
        /// </exception>
        private ItemImageInfo GetCurrentImage(BaseItem item, ImageType type, int imageIndex)
        {
            return item.GetImageInfo(type, imageIndex);
        }

        /// <summary>
        /// Sets the image path.
        /// </summary>
        /// <param name="item">The item.</param>
        /// <param name="type">The type.</param>
        /// <param name="imageIndex">Index of the image.</param>
        /// <param name="path">The path.</param>
        /// <exception cref="ArgumentNullException">imageIndex
        /// or
        /// imageIndex.
        /// </exception>
        private void SetImagePath(BaseItem item, ImageType type, int? imageIndex, string path)
        {
            item.SetImagePath(type, imageIndex ?? 0, _fileSystem.GetFileInfo(path));
        }

        /// <summary>
        /// Gets the save path.
        /// </summary>
        /// <param name="slot">The item, the image type and the index of the image.</param>
        /// <param name="request">The MIME type, and whether to save locally.</param>
        /// <returns>System.String.</returns>
        /// <exception cref="ArgumentNullException">
        /// imageIndex
        /// or
        /// imageIndex.
        /// </exception>
        private string GetStandardSavePath(ImageSlot slot, SaveRequest request)
        {
            var season = slot.Item as Season;
            var extension = GetStandardImageExtension(request.MimeType);

            if (slot.Type == ImageType.Primary && request.SaveLocally)
            {
                if (IsNumberedSeason(season))
                {
                    return GetSeasonImagePath(season, "-poster", extension);
                }
            }

            return GetSeasonFanartOrStandardSavePath(slot, new SavePathOptions(request.SaveLocally, extension), season);
        }

        private string GetSeasonFanartOrStandardSavePath(ImageSlot slot, SavePathOptions options, Season season)
        {
            if (slot.Type == ImageType.Backdrop && options.SaveLocally)
            {
                if (IsNumberedSeasonFirstBackdrop(season, slot.ImageIndex))
                {
                    return GetSeasonImagePath(season, "-fanart", options.Extension);
                }
            }

            return GetThumbOrStandardSavePath(slot, options, season);
        }

        private string GetThumbOrStandardSavePath(ImageSlot slot, SavePathOptions options, Season season)
        {
            if (slot.Type == ImageType.Thumb && options.SaveLocally)
            {
                if (IsNumberedSeason(season))
                {
                    return GetSeasonImagePath(season, "-landscape", options.Extension);
                }

                if (slot.Item.IsInMixedFolder)
                {
                    return GetSavePathForItemInMixedFolder(slot.Item, slot.Type, "landscape", options.Extension);
                }

                return Path.Combine(slot.Item.ContainingFolderPath, "landscape" + options.Extension);
            }

            return GetSeasonBannerOrStandardSavePath(slot, options, season);
        }

        private string GetSeasonBannerOrStandardSavePath(ImageSlot slot, SavePathOptions options, Season season)
        {
            if (slot.Type == ImageType.Banner && options.SaveLocally)
            {
                if (IsNumberedSeason(season))
                {
                    return GetSeasonImagePath(season, "-banner", options.Extension);
                }
            }

            return GetSeasonLogoOrNamedImageSavePath(slot, options, season);
        }

        private string GetSeasonLogoOrNamedImageSavePath(ImageSlot slot, SavePathOptions options, Season season)
        {
            if (slot.Type == ImageType.Logo && options.SaveLocally)
            {
                if (IsNumberedSeason(season))
                {
                    return GetSeasonImagePath(season, "-logo", options.Extension);
                }
            }

            string filename;
            var folderName = UsesFolderImageName(slot.Item, options.SaveLocally) ?
                "folder" :
                "poster";

            filename = GetStandardFilename(slot, new FolderNaming(options.SaveLocally, folderName));

            string path = GetLocalSavePath(slot, new LocalSaveName(options.SaveLocally, filename, options.Extension));

            // None of the save local conditions passed, so store it in our internal folders
            if (string.IsNullOrEmpty(path))
            {
                filename = GetFilenameOrFolderName(filename, folderName);

                path = Path.Combine(slot.Item.GetInternalMetadataPath(), filename + options.Extension);
            }

            return path;
        }

        private string GetStandardFilename(ImageSlot slot, FolderNaming naming)
        {
            string filename;
            switch (slot.Type)
            {
                case ImageType.Art:
                    filename = "clearart";
                    break;
                case ImageType.BoxRear:
                    filename = "back";
                    break;
                case ImageType.Thumb:
                    filename = "landscape";
                    break;
                case ImageType.Disc:
                    filename = GetDiscFilename(slot.Item);
                    break;
                case ImageType.Primary:
                    filename = GetPrimaryFilename(slot.Item, naming);
                    break;
                case ImageType.Backdrop:
                    filename = GetBackdropSaveFilename(slot.Item.GetImages(slot.Type), new BackdropFilenameParts("backdrop", "backdrop", slot.ImageIndex));
                    break;
                default:
                    filename = slot.Type.ToString().ToLowerInvariant();
                    break;
            }

            return filename;
        }

        private static string GetDiscFilename(BaseItem item)
        {
            return item is MusicAlbum ? "cdart" : "disc";
        }

        private static string GetPrimaryFilename(BaseItem item, FolderNaming naming)
        {
            return naming.SaveLocally && item is Episode ? Path.GetFileNameWithoutExtension(item.Path) : naming.FolderName;
        }

        private string GetLocalSavePath(ImageSlot slot, LocalSaveName name)
        {
            string path = null;
            if (name.SaveLocally)
            {
                if (slot.Type == ImageType.Primary && slot.Item is Episode)
                {
                    path = Path.Combine(Path.GetDirectoryName(slot.Item.Path), name.Filename + "-thumb" + name.Extension);
                }
                else if (slot.Item.IsInMixedFolder)
                {
                    path = GetSavePathForItemInMixedFolder(slot.Item, slot.Type, name.Filename, name.Extension);
                }

                if (string.IsNullOrEmpty(path))
                {
                    path = Path.Combine(slot.Item.ContainingFolderPath, name.Filename + name.Extension);
                }
            }

            return path;
        }

        private static string GetFilenameOrFolderName(string filename, string folderName)
        {
            if (string.IsNullOrEmpty(filename))
            {
                filename = folderName;
            }

            return filename;
        }

        private bool UsesFolderImageName(BaseItem item, bool saveLocally)
        {
            return item is MusicAlbum ||
                item is MusicArtist ||
                item is PhotoAlbum ||
                item is Person ||
                (saveLocally && _config.Configuration.ImageSavingConvention == ImageSavingConvention.Legacy);
        }

        private static bool IsNumberedSeason(Season season)
        {
            return season is not null && season.IndexNumber.HasValue;
        }

        private static bool IsNumberedSeasonFirstBackdrop(Season season, int? imageIndex)
        {
            return season is not null
                && season.IndexNumber.HasValue
                && (imageIndex is null || imageIndex == 0);
        }

        private static string GetStandardImageExtension(string mimeType)
        {
            var extension = MimeTypes.ToExtension(mimeType);

            if (string.IsNullOrWhiteSpace(extension))
            {
                throw new ArgumentException(string.Format(CultureInfo.InvariantCulture, "Unable to determine image file extension from mime type {0}", mimeType));
            }

            if (string.Equals(extension, ".jpeg", StringComparison.OrdinalIgnoreCase))
            {
                extension = ".jpg";
            }

            extension = extension.ToLowerInvariant();

            return extension;
        }

        private static string GetSeasonImagePath(Season season, string imageSuffix, string extension)
        {
            var seriesFolder = season.SeriesPath;

            var seasonMarker = season.IndexNumber.Value == 0
                                   ? "-specials"
                                   : season.IndexNumber.Value.ToString("00", CultureInfo.InvariantCulture);

            var imageFilename = "season" + seasonMarker + imageSuffix + extension;

            return Path.Combine(seriesFolder, imageFilename);
        }

        private string GetBackdropSaveFilename(IEnumerable<ItemImageInfo> images, BackdropFilenameParts parts)
        {
            if (parts.Index.HasValue && parts.Index.Value == 0)
            {
                return parts.ZeroIndexFilename;
            }

            var filenames = images.Select(i => Path.GetFileNameWithoutExtension(i.Path)).ToList();

            var current = 1;
            while (filenames.Contains(parts.NumberedIndexPrefix + current.ToString(CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase))
            {
                current++;
            }

            return parts.NumberedIndexPrefix + current.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Gets the compatible save paths.
        /// </summary>
        /// <param name="item">The item.</param>
        /// <param name="type">The type.</param>
        /// <param name="imageIndex">Index of the image.</param>
        /// <param name="mimeType">Type of the MIME.</param>
        /// <returns>IEnumerable{System.String}.</returns>
        /// <exception cref="ArgumentNullException">imageIndex.</exception>
        private string[] GetCompatibleSavePaths(BaseItem item, ImageType type, int? imageIndex, string mimeType)
        {
            var season = item as Season;

            var extension = MimeTypes.ToExtension(mimeType);

            // Backdrop paths
            if (type == ImageType.Backdrop)
            {
                if (!imageIndex.HasValue)
                {
                    throw new ArgumentNullException(nameof(imageIndex));
                }

                if (imageIndex.Value == 0)
                {
                    return GetFirstBackdropCompatibleSavePaths(item, type, season, extension);
                }

                return GetExtraBackdropCompatibleSavePaths(item, type, imageIndex, extension);
            }

            if (type == ImageType.Primary)
            {
                return GetPrimaryCompatibleSavePaths(item, type, season, extension);
            }

            // All other paths are the same
            return new[] { GetStandardSavePath(new ImageSlot(item, type, imageIndex), new SaveRequest(mimeType, true)) };
        }

        private string[] GetFirstBackdropCompatibleSavePaths(BaseItem item, ImageType type, Season season, string extension)
        {
            if (item.IsInMixedFolder)
            {
                return new[] { GetSavePathForItemInMixedFolder(item, type, "fanart", extension) };
            }

            if (season is not null && season.IndexNumber.HasValue)
            {
                return new[] { GetSeasonImagePath(season, "-fanart", extension) };
            }

            return new[]
                {
                    Path.Combine(item.ContainingFolderPath, "fanart" + extension)
                };
        }

        private string[] GetExtraBackdropCompatibleSavePaths(BaseItem item, ImageType type, int? imageIndex, string extension)
        {
            var outputIndex = imageIndex.Value;

            if (item.IsInMixedFolder)
            {
                return new[] { GetSavePathForItemInMixedFolder(item, type, "fanart" + outputIndex.ToString(CultureInfo.InvariantCulture), extension) };
            }

            var extraFanartFilename = GetBackdropSaveFilename(item.GetImages(ImageType.Backdrop), new BackdropFilenameParts("fanart", "fanart", outputIndex));

            var list = new List<string>
            {
                Path.Combine(item.ContainingFolderPath, "extrafanart", extraFanartFilename + extension)
            };

            if (EnableExtraThumbsDuplication)
            {
                list.Add(Path.Combine(item.ContainingFolderPath, "extrathumbs", "thumb" + outputIndex.ToString(CultureInfo.InvariantCulture) + extension));
            }

            return list.ToArray();
        }

        private string[] GetPrimaryCompatibleSavePaths(BaseItem item, ImageType type, Season season, string extension)
        {
            if (season is not null && season.IndexNumber.HasValue)
            {
                return new[] { GetSeasonImagePath(season, "-poster", extension) };
            }

            if (item is Episode)
            {
                var seasonFolder = Path.GetDirectoryName(item.Path);

                var imageFilename = Path.GetFileNameWithoutExtension(item.Path) + "-thumb" + extension;

                return new[] { Path.Combine(seasonFolder, imageFilename) };
            }

            if (item.IsInMixedFolder || item is MusicVideo)
            {
                return new[] { GetSavePathForItemInMixedFolder(item, type, string.Empty, extension) };
            }

            if (item is MusicAlbum || item is MusicArtist)
            {
                return new[] { Path.Combine(item.ContainingFolderPath, "folder" + extension) };
            }

            return new[] { Path.Combine(item.ContainingFolderPath, "poster" + extension) };
        }

        /// <summary>
        /// Gets the save path for item in mixed folder.
        /// </summary>
        /// <param name="item">The item.</param>
        /// <param name="type">The type.</param>
        /// <param name="imageFilename">The image filename.</param>
        /// <param name="extension">The extension.</param>
        /// <returns>System.String.</returns>
        private string GetSavePathForItemInMixedFolder(BaseItem item, ImageType type, string imageFilename, string extension)
        {
            if (type == ImageType.Primary)
            {
                imageFilename = "poster";
            }

            var folder = Path.GetDirectoryName(item.Path);

            return Path.Combine(folder, Path.GetFileNameWithoutExtension(item.Path) + "-" + imageFilename + extension);
        }

#pragma warning disable CA1034 // Parameter object of SaveImage; nested to keep it with its only user
        /// <summary>
        /// The image type, the index of the image and the cancellation token of a save.
        /// </summary>
        /// <param name="Type">The image type.</param>
        /// <param name="ImageIndex">Index of the image.</param>
        /// <param name="CancellationToken">The cancellation token.</param>
        public readonly record struct ImageSaveTarget(ImageType Type, int? ImageIndex, CancellationToken CancellationToken);

        /// <summary>
        /// The image type, the index of the image, whether to save with the media, and the cancellation token of a save.
        /// </summary>
        /// <param name="Type">The image type.</param>
        /// <param name="ImageIndex">Index of the image.</param>
        /// <param name="SaveLocallyWithMedia">Whether to save the image with the media; null to decide from the item.</param>
        /// <param name="CancellationToken">The cancellation token.</param>
        public readonly record struct ImageSaveOptions(ImageType Type, int? ImageIndex, bool? SaveLocallyWithMedia, CancellationToken CancellationToken);
#pragma warning restore CA1034

        private readonly record struct ImageSlot(BaseItem Item, ImageType Type, int? ImageIndex);

        private readonly record struct SavePathOptions(bool SaveLocally, string Extension);

        private readonly record struct SaveRequest(string MimeType, bool SaveLocally);

        private readonly record struct FolderNaming(bool SaveLocally, string FolderName);

        private readonly record struct LocalSaveName(bool SaveLocally, string Filename, string Extension);

        private readonly record struct SaveLocation(string Path, string RetryPath);

        private readonly record struct SavePathSet(string[] Paths, string[] RetryPaths);

        private readonly record struct CurrentImageFile(bool CurrentImageIsLocalFile, string CurrentImagePath);

        private readonly record struct BackdropFilenameParts(string ZeroIndexFilename, string NumberedIndexPrefix, int? Index);
    }
}
