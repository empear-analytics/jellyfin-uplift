#nullable disable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Mime;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Drawing;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.MediaInfo;
using MediaBrowser.Model.Net;
using MediaBrowser.Model.Providers;
using Microsoft.Extensions.Logging;

namespace MediaBrowser.Providers.Manager
{
    /// <summary>
    /// Utilities for managing images attached to items.
    /// </summary>
    public partial class ItemImageProvider
    {
        private readonly ILogger _logger;
        private readonly IProviderManager _providerManager;
        private readonly IFileSystem _fileSystem;
        private static readonly ImageType[] AllImageTypes = Enum.GetValues<ImageType>();

        /// <summary>
        /// Image types that are only one per item.
        /// </summary>
        private static readonly ImageType[] _singularImages =
        {
            ImageType.Primary,
            ImageType.Art,
            ImageType.Banner,
            ImageType.Box,
            ImageType.BoxRear,
            ImageType.Disc,
            ImageType.Logo,
            ImageType.Menu,
            ImageType.Thumb
        };

        /// <summary>
        /// Initializes a new instance of the <see cref="ItemImageProvider"/> class.
        /// </summary>
        /// <param name="logger">The logger.</param>
        /// <param name="providerManager">The provider manager for interacting with provider image references.</param>
        /// <param name="fileSystem">The filesystem.</param>
        public ItemImageProvider(ILogger logger, IProviderManager providerManager, IFileSystem fileSystem)
        {
            _logger = logger;
            _providerManager = providerManager;
            _fileSystem = fileSystem;
        }

        /// <summary>
        /// Removes all existing images from the provided item.
        /// </summary>
        /// <param name="item">The <see cref="BaseItem"/> to remove images from.</param>
        /// <param name="canDeleteLocal">Whether removing images outside metadata folder is allowed.</param>
        /// <returns><c>true</c> if changes were made to the item; otherwise <c>false</c>.</returns>
        public bool RemoveImages(BaseItem item, bool canDeleteLocal = false)
        {
            var singular = new List<ItemImageInfo>();
            var itemMetadataPath = item.GetInternalMetadataPath();
            AddRemovableSingularImages(item, itemMetadataPath, canDeleteLocal, singular);

            foreach (var backdrop in item.GetImages(ImageType.Backdrop))
            {
                var imageInMetadataFolder = backdrop.Path.StartsWith(itemMetadataPath, StringComparison.OrdinalIgnoreCase);
                if (IsRemovableImage(imageInMetadataFolder, canDeleteLocal, item))
                {
                    singular.Add(backdrop);
                }
            }

            PruneImages(item, singular);

            return singular.Count > 0;
        }

        private static void AddRemovableSingularImages(BaseItem item, string itemMetadataPath, bool canDeleteLocal, List<ItemImageInfo> singular)
        {
            for (var i = 0; i < _singularImages.Length; i++)
            {
                var currentImage = item.GetImageInfo(_singularImages[i], 0);
                if (currentImage is not null)
                {
                    var imageInMetadataFolder = currentImage.Path.StartsWith(itemMetadataPath, StringComparison.OrdinalIgnoreCase);
                    if (IsRemovableImage(imageInMetadataFolder, canDeleteLocal, item))
                    {
                        singular.Add(currentImage);
                    }
                }
            }
        }

        private static bool IsRemovableImage(bool imageInMetadataFolder, bool canDeleteLocal, BaseItem item)
        {
            return imageInMetadataFolder || canDeleteLocal || item.IsSaveLocalMetadataEnabled();
        }

        /// <summary>
        /// Verifies existing images have valid paths and adds any new local images provided.
        /// </summary>
        /// <param name="item">The <see cref="BaseItem"/> to validate images for.</param>
        /// <param name="providers">The providers to use, must include <see cref="ILocalImageProvider"/>(s) for local scanning.</param>
        /// <param name="refreshOptions">The refresh options.</param>
        /// <returns><c>true</c> if changes were made to the item; otherwise <c>false</c>.</returns>
        public bool ValidateImages(BaseItem item, IEnumerable<IImageProvider> providers, ImageRefreshOptions refreshOptions)
        {
            var hasChanges = false;
            var directoryService = refreshOptions?.DirectoryService;

            if (item is not Photo)
            {
                var images = providers.OfType<ILocalImageProvider>()
                    .SelectMany(i => i.GetImages(item, directoryService))
                    .ToList();

                if (MergeImages(item, images, refreshOptions))
                {
                    hasChanges = true;
                }
            }

            return hasChanges;
        }

        /// <summary>
        /// Refreshes from the providers according to the given options.
        /// </summary>
        /// <param name="item">The <see cref="BaseItem"/> to gather images for.</param>
        /// <param name="libraryOptions">The library options.</param>
        /// <param name="providers">The providers to query for images.</param>
        /// <param name="refreshOptions">The refresh options.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>The refresh result.</returns>
        public async Task<RefreshResult> RefreshImages(
            BaseItem item,
            LibraryOptions libraryOptions,
            IEnumerable<IImageProvider> providers,
            ImageRefreshOptions refreshOptions,
            CancellationToken cancellationToken)
        {
            var oldBackdropImages = Array.Empty<ItemImageInfo>();
            if (refreshOptions.IsReplacingImage(ImageType.Backdrop))
            {
                oldBackdropImages = item.GetImages(ImageType.Backdrop).ToArray();
            }

            var result = new RefreshResult { UpdateType = ItemUpdateType.None };

            var typeName = item.GetType().Name;
            var typeOptions = libraryOptions.GetTypeOptions(typeName) ?? new TypeOptions { Type = typeName };

            // track library limits, adding buffer to allow lazy replacing of current images
            var backdropLimit = typeOptions.GetLimit(ImageType.Backdrop) + oldBackdropImages.Length;
            var downloadedImages = new List<ImageType>();

            foreach (var provider in providers)
            {
                if (provider is IRemoteImageProvider remoteProvider)
                {
                    await RefreshFromProvider(item, remoteProvider, refreshOptions, typeOptions, backdropLimit, downloadedImages, result, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                if (provider is IDynamicImageProvider dynamicImageProvider)
                {
                    await RefreshFromProvider(item, dynamicImageProvider, refreshOptions, typeOptions, downloadedImages, result, cancellationToken).ConfigureAwait(false);
                }
            }

            // Only delete existing multi-images if new ones were added
            if (HasNewBackdropImages(item, oldBackdropImages))
            {
                PruneImages(item, oldBackdropImages);
            }

            return result;
        }

        private static bool HasNewBackdropImages(BaseItem item, ItemImageInfo[] oldBackdropImages)
        {
            return oldBackdropImages.Length > 0 && oldBackdropImages.Length < item.GetImages(ImageType.Backdrop).Count();
        }

        /// <summary>
        /// Refreshes from a dynamic provider.
        /// </summary>
        private async Task RefreshFromProvider(
            BaseItem item,
            IDynamicImageProvider provider,
            ImageRefreshOptions refreshOptions,
            TypeOptions savedOptions,
            List<ImageType> downloadedImages,
            RefreshResult result,
            CancellationToken cancellationToken)
        {
            try
            {
                var images = provider.GetSupportedImages(item);

                var context = new DynamicImageRefreshContext(item, provider, refreshOptions, downloadedImages, result);
                foreach (var imageType in images)
                {
                    if (!savedOptions.IsEnabled(imageType))
                    {
                        continue;
                    }

                    await RefreshDynamicImage(context, imageType, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                result.Failures++;
                result.ErrorMessage = ex.Message;
                _logger.LogError(ex, "Error in {Provider} for {Item}", provider.Name, item.Path ?? item.Name);
            }
        }

        private async Task RefreshDynamicImage(DynamicImageRefreshContext context, ImageType imageType, CancellationToken cancellationToken)
        {
            if (IsImageMissingOrReplaced(context.Item, imageType, context.RefreshOptions, context.DownloadedImages))
            {
                _logger.LogDebug("Running {Provider} for {Item}", context.Provider.GetType().Name, context.Item.Path ?? context.Item.Name);

                var response = await context.Provider.GetImage(context.Item, imageType, cancellationToken).ConfigureAwait(false);

                if (response.HasImage)
                {
                    await SaveDynamicImageResponse(context.Item, response, imageType, cancellationToken).ConfigureAwait(false);

                    context.DownloadedImages.Add(imageType);
                    context.Result.UpdateType |= ItemUpdateType.ImageUpdate;
                }
            }
        }

        private async Task SaveDynamicImageResponse(BaseItem item, DynamicImageResponse response, ImageType imageType, CancellationToken cancellationToken)
        {
            if (string.IsNullOrEmpty(response.Path))
            {
                var mimeType = response.Format.GetMimeType();

                await _providerManager.SaveImage(item, response.Stream, mimeType, imageType, null, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                if (response.Protocol == MediaProtocol.Http)
                {
                    _logger.LogDebug("Setting image url into item {Item}", item.Id);
                    var index = item.AllowsMultipleImages(imageType) ? item.GetImages(imageType).Count() : 0;
                    item.SetImage(
                        new ItemImageInfo
                        {
                            Path = response.Path,
                            Type = imageType
                        },
                        index);
                }
                else
                {
                    var mimeType = MimeTypes.GetMimeType(response.Path);

                    await _providerManager.SaveImage(item, response.Path, mimeType, imageType, null, null, cancellationToken).ConfigureAwait(false);
                }
            }
        }

        /// <summary>
        /// Refreshes from a remote provider.
        /// </summary>
        /// <param name="item">The item.</param>
        /// <param name="provider">The provider.</param>
        /// <param name="refreshOptions">The refresh options.</param>
        /// <param name="savedOptions">The saved options.</param>
        /// <param name="backdropLimit">The backdrop limit.</param>
        /// <param name="downloadedImages">The downloaded images.</param>
        /// <param name="result">The result.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>Task.</returns>
        private async Task RefreshFromProvider(
            BaseItem item,
            IRemoteImageProvider provider,
            ImageRefreshOptions refreshOptions,
            TypeOptions savedOptions,
            int backdropLimit,
            List<ImageType> downloadedImages,
            RefreshResult result,
            CancellationToken cancellationToken)
        {
            try
            {
                if (!item.SupportsRemoteImageDownloading)
                {
                    return;
                }

                if (IsNotReplacingAnyImages(refreshOptions) &&
                    ContainsImages(item, provider.GetSupportedImages(item).ToList(), savedOptions, backdropLimit))
                {
                    return;
                }

                _logger.LogDebug("Running {Provider} for {Item}", provider.GetType().Name, item.Path ?? item.Name);

                var images = await _providerManager.GetAvailableRemoteImages(
                    item,
                    new RemoteImageQuery(provider.Name)
                    {
                        IncludeAllLanguages = true,
                        IncludeDisabledProviders = false,
                    },
                    cancellationToken).ConfigureAwait(false);

                var list = images.ToList();
                int minWidth;

                var singularContext = new SingularImagesContext(item, provider, refreshOptions, savedOptions, downloadedImages, result, list);
                await DownloadSingularImages(singularContext, cancellationToken).ConfigureAwait(false);

                minWidth = savedOptions.GetMinWidth(ImageType.Backdrop);
                var listWithNoLangFirst = list.OrderByDescending(i => string.IsNullOrEmpty(i.Language));
                await DownloadMultiImages(item, new MultiImageDownloadParts(ImageType.Backdrop, refreshOptions, backdropLimit, provider, result, listWithNoLangFirst, minWidth), cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                RecordProviderFailure(result, ex, provider, item);
            }
        }

        private async Task DownloadSingularImages(SingularImagesContext context, CancellationToken cancellationToken)
        {
            int minWidth;

            foreach (var imageType in _singularImages)
            {
                if (!context.SavedOptions.IsEnabled(imageType))
                {
                    continue;
                }

                if (!IsImageMissingOrReplaced(context.Item, imageType, context.RefreshOptions, context.DownloadedImages))
                {
                    continue;
                }

                minWidth = context.SavedOptions.GetMinWidth(imageType);
                var downloaded = await DownloadImage(context.Item, context.Provider, new ImageDownloadParts(context.Result, context.List, minWidth, imageType), cancellationToken).ConfigureAwait(false);

                if (downloaded)
                {
                    context.DownloadedImages.Add(imageType);
                }
            }
        }

        private static bool IsImageMissingOrReplaced(BaseItem item, ImageType imageType, ImageRefreshOptions refreshOptions, List<ImageType> downloadedImages)
        {
            return !item.HasImage(imageType) || (refreshOptions.IsReplacingImage(imageType) && !downloadedImages.Contains(imageType));
        }

        private void RecordProviderFailure(RefreshResult result, Exception ex, IImageProvider provider, BaseItem item)
        {
            result.Failures++;
            result.ErrorMessage = ex.Message;
            _logger.LogError(ex, "Error in {Provider} for {Item}", provider.Name, item.Path ?? item.Name);
        }

        private static bool IsNotReplacingAnyImages(ImageRefreshOptions refreshOptions)
        {
            return !refreshOptions.ReplaceAllImages &&
                refreshOptions.ReplaceImages.Count == 0;
        }

        /// <summary>
        /// Determines if an item already contains the given images.
        /// </summary>
        /// <param name="item">The item.</param>
        /// <param name="images">The images.</param>
        /// <param name="savedOptions">The saved options.</param>
        /// <param name="backdropLimit">The backdrop limit.</param>
        /// <returns><c>true</c> if the specified item contains images; otherwise, <c>false</c>.</returns>
        private bool ContainsImages(BaseItem item, List<ImageType> images, TypeOptions savedOptions, int backdropLimit)
        {
            // Using .Any causes the creation of a DisplayClass aka. variable capture
            for (var i = 0; i < _singularImages.Length; i++)
            {
                var type = _singularImages[i];
                if (IsMissingEnabledImage(item, images, savedOptions, type))
                {
                    return false;
                }
            }

            if (images.Contains(ImageType.Backdrop) && item.GetImages(ImageType.Backdrop).Count() < backdropLimit)
            {
                return false;
            }

            return true;
        }

        private static bool IsMissingEnabledImage(BaseItem item, List<ImageType> images, TypeOptions savedOptions, ImageType type)
        {
            return images.Contains(type) && !item.HasImage(type) && savedOptions.GetLimit(type) > 0;
        }

        private void PruneImages(BaseItem item, IReadOnlyList<ItemImageInfo> images)
        {
            foreach (var image in images)
            {
                DeleteLocalImageFile(image);
            }

            item.RemoveImages(images);

            // Cleanup old metadata directory for episodes if empty, as long as it's not a virtual item
            if (item is Episode && !item.IsVirtualItem)
            {
                var oldLocalMetadataDirectory = Path.Combine(item.ContainingFolderPath, "metadata");
                if (_fileSystem.DirectoryExists(oldLocalMetadataDirectory) && !_fileSystem.GetFiles(oldLocalMetadataDirectory).Any())
                {
                    Directory.Delete(oldLocalMetadataDirectory);
                }
            }
        }

        private void DeleteLocalImageFile(ItemImageInfo image)
        {
            if (image.IsLocalFile)
            {
                try
                {
                    _fileSystem.DeleteFile(image.Path);
                }
                catch (FileNotFoundException)
                {
                    // Nothing to do, already gone
                }
                catch (DirectoryNotFoundException)
                {
                    // Nothing to do, already gone
                }
                catch (UnauthorizedAccessException ex)
                {
                    _logger.LogWarning(ex, "Unable to delete {Image}", image.Path);
                }
            }
        }

        /// <summary>
        /// Merges a list of images into the provided item, validating existing images and replacing them or adding new images as necessary.
        /// </summary>
        /// <param name="refreshOptions">The refresh options.</param>
        /// <param name="dontReplaceImages">List of imageTypes to remove from ReplaceImages.</param>
        public void UpdateReplaceImages(ImageRefreshOptions refreshOptions, ICollection<ImageType> dontReplaceImages)
        {
            if (refreshOptions is not null)
            {
                if (refreshOptions.ReplaceAllImages)
                {
                    refreshOptions.ReplaceAllImages = false;
                    refreshOptions.ReplaceImages = AllImageTypes.ToList();
                }

                refreshOptions.ReplaceImages = refreshOptions.ReplaceImages.Except(dontReplaceImages).ToList();
            }
        }

        /// <summary>
        /// Merges a list of images into the provided item, validating existing images and replacing them or adding new images as necessary.
        /// </summary>
        /// <param name="item">The <see cref="BaseItem"/> to modify.</param>
        /// <param name="images">The new images to place in <c>item</c>.</param>
        /// <param name="refreshOptions">The refresh options.</param>
        /// <returns><c>true</c> if changes were made to the item; otherwise <c>false</c>.</returns>
        public bool MergeImages(BaseItem item, IReadOnlyList<LocalImageInfo> images, ImageRefreshOptions refreshOptions)
        {
            var changed = item.ValidateImages();
            var foundImageTypes = new List<ImageType>();
            changed = MergeSingularImages(item, images, foundImageTypes, changed);

            bool hasBackdrop = false;
            bool backdropStoredWithMedia = false;

            foreach (var image in images)
            {
                if (image.Type != ImageType.Backdrop)
                {
                    continue;
                }

                hasBackdrop = true;

                if (IsStoredWithMedia(item, image))
                {
                    backdropStoredWithMedia = true;
                    break;
                }
            }

            var backdropContext = new BackdropMergeContext(item, images, hasBackdrop, backdropStoredWithMedia);
            changed = MergeBackdropImages(backdropContext, foundImageTypes, changed);

            if (foundImageTypes.Count > 0)
            {
                UpdateReplaceImages(refreshOptions, foundImageTypes);
            }

            return changed;
        }

        private static bool IsStoredWithMedia(BaseItem item, LocalImageInfo image)
        {
            return item.ContainingFolderPath is not null && item.ContainingFolderPath.Contains(Path.GetDirectoryName(image.FileInfo.FullName), StringComparison.OrdinalIgnoreCase);
        }

        private bool RefreshImageDateModified(ItemImageInfo currentImage, LocalImageInfo image, bool changed)
        {
            var newDateModified = _fileSystem.GetLastWriteTimeUtc(image.FileInfo);

            // If date changed then we need to reset saved image dimensions. Stores such as PostgreSQL keep
            // only microseconds, so an exact comparison would treat every unchanged image as modified.
            if (IsDateChangedWithDimensions(currentImage, newDateModified))
            {
                currentImage.Width = 0;
                currentImage.Height = 0;
                changed = true;
            }

            currentImage.DateModified = newDateModified;

            return changed;
        }

        private static bool IsDateChangedWithDimensions(ItemImageInfo currentImage, DateTime newDateModified)
        {
            return Math.Abs((currentImage.DateModified - newDateModified).TotalSeconds) > 1 && (currentImage.Width > 0 || currentImage.Height > 0);
        }

        private bool MergeBackdropImages(BackdropMergeContext context, List<ImageType> foundImageTypes, bool changed)
        {
            if (context.HasBackdrop)
            {
                if (UpdateMultiImages(context.Item, context.Images, ImageType.Backdrop))
                {
                    changed = true;
                }

                if (context.BackdropStoredWithMedia)
                {
                    foundImageTypes.Add(ImageType.Backdrop);
                }
            }

            return changed;
        }

        private bool MergeSingularImages(BaseItem item, IReadOnlyList<LocalImageInfo> images, List<ImageType> foundImageTypes, bool changed)
        {
            for (var i = 0; i < _singularImages.Length; i++)
            {
                var type = _singularImages[i];
                var image = GetFirstLocalImageInfoByType(images, type);
                if (image is not null)
                {
                    var currentImage = item.GetImageInfo(type, 0);
                    // if image file is stored with media, don't replace that later
                    if (item.ContainingFolderPath is not null && item.ContainingFolderPath.Contains(Path.GetDirectoryName(image.FileInfo.FullName), StringComparison.OrdinalIgnoreCase))
                    {
                        foundImageTypes.Add(type);
                    }

                    if (currentImage is null || !string.Equals(currentImage.Path, image.FileInfo.FullName, StringComparison.OrdinalIgnoreCase))
                    {
                        item.SetImagePath(type, image.FileInfo);
                        changed = true;
                    }
                    else
                    {
                        changed = RefreshImageDateModified(currentImage, image, changed);
                    }
                }
            }

            return changed;
        }

        private static LocalImageInfo GetFirstLocalImageInfoByType(IReadOnlyList<LocalImageInfo> images, ImageType type)
        {
            var len = images.Count;
            for (var i = 0; i < len; i++)
            {
                var image = images[i];
                if (image.Type == type)
                {
                    return image;
                }
            }

            return null;
        }

        private bool UpdateMultiImages(BaseItem item, IReadOnlyList<LocalImageInfo> images, ImageType type)
        {
            var changed = false;

            var newImageFileInfos = images
                .Where(i => i.Type == type)
                .Select(i => i.FileInfo)
                .ToList();

            if (item.AddImages(type, newImageFileInfos))
            {
                changed = true;
            }

            return changed;
        }

        private readonly record struct BackdropMergeContext(BaseItem Item, IReadOnlyList<LocalImageInfo> Images, bool HasBackdrop, bool BackdropStoredWithMedia);

        private readonly record struct SingularImagesContext(BaseItem Item, IRemoteImageProvider Provider, ImageRefreshOptions RefreshOptions, TypeOptions SavedOptions, List<ImageType> DownloadedImages, RefreshResult Result, List<RemoteImageInfo> List);

        private readonly record struct DynamicImageRefreshContext(BaseItem Item, IDynamicImageProvider Provider, ImageRefreshOptions RefreshOptions, List<ImageType> DownloadedImages, RefreshResult Result);
    }
}
