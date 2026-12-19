using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Mime;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AsyncKeyedLock;
using Jellyfin.Data.Enums;
using Jellyfin.Data.Events;
using Jellyfin.Extensions;
using Jellyfin.Extensions.Json;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller;
using MediaBrowser.Controller.BaseItemManager;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Lyrics;
using MediaBrowser.Controller.MediaSegments;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Subtitles;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Extensions;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Net;
using MediaBrowser.Model.Providers;
using MediaBrowser.Model.Querying;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Book = MediaBrowser.Controller.Entities.Book;
using Episode = MediaBrowser.Controller.Entities.TV.Episode;
using Movie = MediaBrowser.Controller.Entities.Movies.Movie;
using MusicAlbum = MediaBrowser.Controller.Entities.Audio.MusicAlbum;
using Season = MediaBrowser.Controller.Entities.TV.Season;
using Series = MediaBrowser.Controller.Entities.TV.Series;

namespace MediaBrowser.Providers.Manager
{
    /// <summary>
    /// Class ProviderManager.
    /// </summary>
    public partial class ProviderManager : IProviderManager, IDisposable
    {
        private readonly Lock _refreshQueueLock = new();
        private readonly ILogger<ProviderManager> _logger;
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly ILibraryMonitor _libraryMonitor;
        private readonly IFileSystem _fileSystem;
        private readonly IServerApplicationPaths _appPaths;
        private readonly ILibraryManager _libraryManager;
        private readonly ISubtitleManager _subtitleManager;
        private readonly ILyricManager _lyricManager;
        private readonly IServerConfigurationManager _configurationManager;
        private readonly IBaseItemManager _baseItemManager;
        private readonly ConcurrentDictionary<Guid, double> _activeRefreshes = new();
        private readonly CancellationTokenSource _disposeCancellationTokenSource = new();
        private readonly PriorityQueue<(Guid ItemId, MetadataRefreshOptions RefreshOptions), RefreshPriority> _refreshQueue = new();
        private readonly IMemoryCache _memoryCache;
        private readonly IMediaSegmentManager _mediaSegmentManager;
        private readonly ISimilarItemsManager _similarItemsManager;
        private readonly AsyncKeyedLocker<string> _imageSaveLock = new(o =>
        {
            o.PoolSize = 20;
            o.PoolInitialFill = 1;
        });

        /// <summary>
        /// Cache for ordered metadata providers per library/item type combination.
        /// Key: (LibraryPath, ItemTypeName, IncludeDisabled, ForceEnableInternetMetadata), where
        /// LibraryPath is the collection folder path the library options are stored against.
        /// Value: Array of ordered metadata providers (before per-item filtering).
        /// </summary>
        private readonly ConcurrentDictionary<MetadataProviderCacheKey, IMetadataProvider[]> _metadataProviderCache = new();

        private IImageProvider[] _imageProviders = [];
        private IMetadataService[] _metadataServices = [];
        private IMetadataProvider[] _metadataProviders = [];
        private IMetadataSaver[] _savers = [];
        private IExternalId[] _externalIds = [];
        private IExternalUrlProvider[] _externalUrlProviders = [];
        private bool _isProcessingRefreshQueue;
        private bool _disposed;

        /// <summary>
        /// Initializes a new instance of the <see cref="ProviderManager"/> class.
        /// </summary>
        /// <param name="httpClientFactory">The Http client factory.</param>
        /// <param name="subtitleManager">The subtitle manager.</param>
        /// <param name="configurationManager">The configuration manager.</param>
        /// <param name="libraryMonitor">The library monitor.</param>
        /// <param name="logger">The logger.</param>
        /// <param name="fileSystem">The filesystem.</param>
        /// <param name="appPaths">The server application paths.</param>
        /// <param name="libraryManager">The library manager.</param>
        /// <param name="baseItemManager">The BaseItem manager.</param>
        /// <param name="lyricManager">The lyric manager.</param>
        /// <param name="memoryCache">The memory cache.</param>
        /// <param name="mediaSegmentManager">The media segment manager.</param>
        /// <param name="similarItemsManager">The similar items manager.</param>
        public ProviderManager(
            IHttpClientFactory httpClientFactory,
            ISubtitleManager subtitleManager,
            IServerConfigurationManager configurationManager,
            ILibraryMonitor libraryMonitor,
            ILogger<ProviderManager> logger,
            IFileSystem fileSystem,
            IServerApplicationPaths appPaths,
            ILibraryManager libraryManager,
            IBaseItemManager baseItemManager,
            ILyricManager lyricManager,
            IMemoryCache memoryCache,
            IMediaSegmentManager mediaSegmentManager,
            ISimilarItemsManager similarItemsManager)
        {
            _logger = logger;
            _httpClientFactory = httpClientFactory;
            _configurationManager = configurationManager;
            _libraryMonitor = libraryMonitor;
            _fileSystem = fileSystem;
            _appPaths = appPaths;
            _libraryManager = libraryManager;
            _subtitleManager = subtitleManager;
            _baseItemManager = baseItemManager;
            _lyricManager = lyricManager;
            _memoryCache = memoryCache;
            _mediaSegmentManager = mediaSegmentManager;
            _similarItemsManager = similarItemsManager;

            CollectionFolder.LibraryOptionsUpdated += OnLibraryOptionsUpdated;
            _configurationManager.ConfigurationUpdated += OnConfigurationUpdated;
        }

        /// <inheritdoc/>
        public event EventHandler<GenericEventArgs<BaseItem>>? RefreshStarted;

        /// <inheritdoc/>
        public event EventHandler<GenericEventArgs<BaseItem>>? RefreshCompleted;

        /// <inheritdoc/>
        public event EventHandler<GenericEventArgs<Tuple<BaseItem, double>>>? RefreshProgress;

        /// <inheritdoc/>
        public Task<ItemUpdateType> RefreshSingleItem(BaseItem item, MetadataRefreshOptions options, CancellationToken cancellationToken)
        {
            var type = item.GetType();

            var service = _metadataServices.FirstOrDefault(current => current.CanRefreshPrimary(type))
                ?? _metadataServices.FirstOrDefault(current => current.CanRefresh(item));

            if (service is null)
            {
                _logger.LogError("Unable to find a metadata service for item of type {TypeName}", type.Name);
                return Task.FromResult(ItemUpdateType.None);
            }

            return service.RefreshMetadata(item, options, cancellationToken);
        }

        /// <inheritdoc/>
        public async Task<IEnumerable<RemoteImageInfo>> GetAvailableRemoteImages(BaseItem item, RemoteImageQuery query, CancellationToken cancellationToken)
        {
            var providers = GetRemoteImageProviders(item, query.IncludeDisabledProviders);

            if (!string.IsNullOrEmpty(query.ProviderName))
            {
                var providerName = query.ProviderName;

                providers = providers.Where(i => string.Equals(i.Name, providerName, StringComparison.OrdinalIgnoreCase));
            }

            if (query.ImageType is not null)
            {
                providers = providers.Where(i => i.GetSupportedImages(item).Contains(query.ImageType.Value));
            }

            var preferredLanguage = item.GetPreferredMetadataLanguage();

            var tasks = providers.Select(i => GetImages(item, i, new RemoteImageRequest(preferredLanguage, query.IncludeAllLanguages, cancellationToken), query.ImageType));

            var results = await Task.WhenAll(tasks).ConfigureAwait(false);

            return results.SelectMany(i => i);
        }

        /// <summary>
        /// Gets the images.
        /// </summary>
        /// <param name="item">The item.</param>
        /// <param name="provider">The provider.</param>
        /// <param name="request">The preferred language, whether to include all languages in results, and the cancellation token.</param>
        /// <param name="type">The type.</param>
        /// <returns>Task{IEnumerable{RemoteImageInfo}}.</returns>
        private async Task<IEnumerable<RemoteImageInfo>> GetImages(
            BaseItem item,
            IRemoteImageProvider provider,
            RemoteImageRequest request,
            ImageType? type = null)
        {
            bool hasPreferredLanguage = !string.IsNullOrWhiteSpace(request.PreferredLanguage);

            try
            {
                var result = await provider.GetImages(item, request.CancellationToken).ConfigureAwait(false);

                if (type.HasValue)
                {
                    result = result.Where(i => i.Type == type.Value);
                }

                if (!request.IncludeAllLanguages && hasPreferredLanguage)
                {
                    // Filter out languages that do not match the preferred languages.
                    //
                    // TODO: should exception case of "en" (English) eventually be removed?
                    result = result.Where(i => string.IsNullOrWhiteSpace(i.Language) ||
                                               string.Equals(request.PreferredLanguage, i.Language, StringComparison.OrdinalIgnoreCase) ||
                                               string.Equals(i.Language, "en", StringComparison.OrdinalIgnoreCase));
                }

                return result.OrderByLanguageDescending(request.PreferredLanguage);
            }
            catch (OperationCanceledException)
            {
                return Enumerable.Empty<RemoteImageInfo>();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "{ProviderName} failed in GetImageInfos for type {ItemType} at {ItemPath}", provider.GetType().Name, item.GetType().Name, item.Path);
                return Enumerable.Empty<RemoteImageInfo>();
            }
        }

        /// <inheritdoc/>
        public IEnumerable<ImageProviderInfo> GetRemoteImageProviderInfo(BaseItem item)
        {
            return GetRemoteImageProviders(item, true).Select(i => new ImageProviderInfo(i.Name, i.GetSupportedImages(item).ToArray()));
        }

        private IEnumerable<IRemoteImageProvider> GetRemoteImageProviders(BaseItem item, bool includeDisabled)
        {
            var options = GetMetadataOptions(item);
            var libraryOptions = _libraryManager.GetLibraryOptions(item);

            return GetImageProvidersInternal(
                item,
                libraryOptions,
                options,
                new ImageProviderFilter(new ImageRefreshOptions(new DirectoryService(_fileSystem)), includeDisabled)).OfType<IRemoteImageProvider>();
        }

        /// <inheritdoc/>
        public IEnumerable<IImageProvider> GetImageProviders(BaseItem item, ImageRefreshOptions refreshOptions)
        {
            return GetImageProvidersInternal(item, _libraryManager.GetLibraryOptions(item), GetMetadataOptions(item), new ImageProviderFilter(refreshOptions, false));
        }

        private IEnumerable<IImageProvider> GetImageProvidersInternal(BaseItem item, LibraryOptions libraryOptions, MetadataOptions options, ImageProviderFilter filter)
        {
            var typeOptions = libraryOptions.GetTypeOptions(item.GetType().Name);
            var fetcherOrder = typeOptions?.ImageFetcherOrder ?? options.ImageFetcherOrder;

            return _imageProviders.Where(i => CanRefreshImages(i, item, typeOptions, filter))
                .OrderBy(i => GetConfiguredOrder(fetcherOrder, i.Name))
                .ThenBy(GetDefaultOrder);
        }

        private bool CanRefreshImages(
            IImageProvider provider,
            BaseItem item,
            TypeOptions? libraryTypeOptions,
            ImageProviderFilter filter)
        {
            try
            {
                if (!provider.Supports(item))
                {
                    return false;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "{ProviderName} failed in Supports for type {ItemType} at {ItemPath}", provider.GetType().Name, item.GetType().Name, item.Path);
                return false;
            }

            if (filter.IncludeDisabled || provider is ILocalImageProvider)
            {
                return true;
            }

            return CanRefreshNonLocalImages(provider, item, libraryTypeOptions, filter.RefreshOptions);
        }

        private bool CanRefreshNonLocalImages(
            IImageProvider provider,
            BaseItem item,
            TypeOptions? libraryTypeOptions,
            ImageRefreshOptions refreshOptions)
        {
            if (item.IsLocked && refreshOptions.ImageRefreshMode != MetadataRefreshMode.FullRefresh)
            {
                return false;
            }

            // Extras have no identity of their own in an online database, so remote artwork for them
            // is always some other item's. Local and dynamic providers still apply, so an extra can
            // keep an embedded thumbnail or an extracted frame.
            if (item.ExtraType.HasValue && provider is IRemoteImageProvider)
            {
                return false;
            }

            return _baseItemManager.IsImageFetcherEnabled(item, libraryTypeOptions, provider.Name);
        }

        /// <inheritdoc />
        public IEnumerable<IMetadataProvider<T>> GetMetadataProviders<T>(BaseItem item, LibraryOptions libraryOptions)
            where T : BaseItem
        {
            var globalMetadataOptions = GetMetadataOptions(item);
            var libraryPath = GetLibraryPathForItem(item);

            return GetMetadataProvidersInternal<T>(item, new MetadataProviderQuery(libraryOptions, globalMetadataOptions, false, false, libraryPath));
        }

        /// <summary>
        /// Gets metadata providers for the specified item.
        /// </summary>
        /// <typeparam name="T">The item type.</typeparam>
        /// <param name="item">The item.</param>
        /// <param name="libraryOptions">The library options.</param>
        /// <param name="includeDisabled">Whether to include disabled providers.</param>
        /// <returns>The metadata providers.</returns>
        public IEnumerable<IMetadataProvider<T>> GetMetadataProviders<T>(BaseItem item, LibraryOptions libraryOptions, bool includeDisabled)
            where T : BaseItem
        {
            var globalMetadataOptions = GetMetadataOptions(item);
            var libraryPath = GetLibraryPathForItem(item);

            return GetMetadataProvidersInternal<T>(item, new MetadataProviderQuery(libraryOptions, globalMetadataOptions, includeDisabled, false, libraryPath));
        }

        private string GetLibraryPathForItem(BaseItem item)
        {
            if (item is CollectionFolder collectionFolder)
            {
                return collectionFolder.Path ?? string.Empty;
            }

            return _libraryManager.GetCollectionFolders(item)
                .Find(folder => folder is CollectionFolder)?.Path ?? string.Empty;
        }

        /// <inheritdoc />
        public IEnumerable<IMetadataSaver> GetMetadataSavers(BaseItem item, LibraryOptions libraryOptions)
        {
            return _savers.Where(i => IsSaverEnabledForItem(i, item, new SaverFilter(libraryOptions, ItemUpdateType.MetadataEdit, false)));
        }

        private IEnumerable<IMetadataProvider<T>> GetMetadataProvidersInternal<T>(BaseItem item, MetadataProviderQuery query)
            where T : BaseItem
        {
            var typeOptions = query.LibraryOptions.GetTypeOptions(item.GetType().Name);

            var orderedProviders = GetOrCreateOrderedProviders<T>(item.GetType().Name, query);

            return orderedProviders.Where(i => CanRefreshMetadata(i, item, typeOptions, new ProviderInclusion(query.IncludeDisabled, query.ForceEnableInternetMetadata)));
        }

        private IMetadataProvider<T>[] GetOrCreateOrderedProviders<T>(
            string itemTypeName,
            MetadataProviderQuery query)
            where T : BaseItem
        {
            var cacheKey = new MetadataProviderCacheKey(query.LibraryPath, itemTypeName, query.IncludeDisabled, query.ForceEnableInternetMetadata);
            if (_metadataProviderCache.TryGetValue(cacheKey, out var cachedProviders))
            {
                return cachedProviders.OfType<IMetadataProvider<T>>().ToArray();
            }

            var localMetadataReaderOrder = query.LibraryOptions.LocalMetadataReaderOrder ?? query.GlobalMetadataOptions.LocalMetadataReaderOrder;
            var typeOptions = query.LibraryOptions.GetTypeOptions(itemTypeName);
            var metadataFetcherOrder = typeOptions?.MetadataFetcherOrder ?? query.GlobalMetadataOptions.MetadataFetcherOrder;

            var orderedProviders = _metadataProviders.OfType<IMetadataProvider<T>>()
                .Where(i => CanRefreshMetadataForCache(i, typeOptions, query.IncludeDisabled, query.ForceEnableInternetMetadata))
                .OrderBy(i =>
                    // local and remote providers will be interleaved in the final order
                    // only relative order within a type matters: consumers of the list filter to one or the other
                    i switch
                    {
                        ILocalMetadataProvider => GetConfiguredOrder(localMetadataReaderOrder, i.Name),
                        IRemoteMetadataProvider => GetConfiguredOrder(metadataFetcherOrder, i.Name),
                        // Default to end
                        _ => int.MaxValue
                    })
                .ThenBy(GetDefaultOrder)
                .ToArray();

            _metadataProviderCache.TryAdd(cacheKey, orderedProviders.Cast<IMetadataProvider>().ToArray());

            return orderedProviders;
        }

        private static bool CanRefreshMetadataForCache(
            IMetadataProvider provider,
            TypeOptions? libraryTypeOptions,
            bool includeDisabled,
            bool forceEnableInternetMetadata)
        {
            if (includeDisabled)
            {
                return true;
            }

            if (forceEnableInternetMetadata || provider is not IRemoteMetadataProvider)
            {
                return true;
            }

            if (libraryTypeOptions?.MetadataFetchers is { Length: > 0 } metadataFetchers)
            {
                return metadataFetchers.Contains(provider.Name, StringComparer.OrdinalIgnoreCase);
            }

            return true;
        }

        private bool CanRefreshMetadata(
            IMetadataProvider provider,
            BaseItem item,
            TypeOptions? libraryTypeOptions,
            ProviderInclusion inclusion)
        {
            if (!item.SupportsLocalMetadata && provider is ILocalMetadataProvider)
            {
                return false;
            }

            if (inclusion.IncludeDisabled)
            {
                return true;
            }

            // If locked only allow local providers
            if (IsLockedAgainstProvider(item, provider))
            {
                return false;
            }

            return CanRefreshRemoteMetadata(provider, item, libraryTypeOptions, inclusion.ForceEnableInternetMetadata);
        }

        private bool CanRefreshRemoteMetadata(
            IMetadataProvider provider,
            BaseItem item,
            TypeOptions? libraryTypeOptions,
            bool forceEnableInternetMetadata)
        {
            if (forceEnableInternetMetadata || provider is not IRemoteMetadataProvider)
            {
                return true;
            }

            // An extra is a local file belonging to another item and has no identity of its own in an
            // online database. Looking it up matches whatever the surrounding folder happens to be
            // called and overwrites the extra's name with a different item's title.
            if (item.ExtraType.HasValue && provider is IRemoteMetadataProvider)
            {
                return false;
            }

            // Artists without a folder structure that are derived from metadata have no real path in the library,
            // so GetLibraryOptions returns null. Allow all providers through rather than blocking them.
            if (item is MusicArtist && libraryTypeOptions is null)
            {
                return true;
            }

            return _baseItemManager.IsMetadataFetcherEnabled(item, libraryTypeOptions, provider.Name);
        }

        private static bool IsLockedAgainstProvider(BaseItem item, IMetadataProvider provider)
        {
            return item.IsLocked && provider is not ILocalMetadataProvider && provider is not IForcedProvider;
        }

        private static int GetConfiguredOrder(string[] order, string providerName)
        {
            var index = Array.IndexOf(order, providerName);

            if (index != -1)
            {
                return index;
            }

            // default to end
            return int.MaxValue;
        }

        private static int GetDefaultOrder(object provider)
        {
            if (provider is IHasOrder hasOrder)
            {
                return hasOrder.Order;
            }

            // after items that want to be first (~0) but before items that want to be last (~100)
            return 50;
        }

        /// <inheritdoc/>
        public MetadataPluginSummary[] GetAllMetadataPlugins()
        {
            return new[]
            {
                GetPluginSummary<Movie>(),
                GetPluginSummary<BoxSet>(),
                GetPluginSummary<Book>(),
                GetPluginSummary<Series>(),
                GetPluginSummary<Season>(),
                GetPluginSummary<Episode>(),
                GetPluginSummary<MusicAlbum>(),
                GetPluginSummary<MusicArtist>(),
                GetPluginSummary<Audio>(),
                GetPluginSummary<AudioBook>(),
                GetPluginSummary<Studio>(),
                GetPluginSummary<MusicVideo>(),
                GetPluginSummary<Video>()
            };
        }

        private MetadataPluginSummary GetPluginSummary<T>()
            where T : BaseItem, new()
        {
            // Give it a dummy path just so that it looks like a file system item
            var dummy = new T
            {
                Path = Path.Combine(_appPaths.InternalMetadataPath, "dummy"),
                ParentId = Guid.NewGuid()
            };

            var options = GetMetadataOptions(dummy);

            var summary = new MetadataPluginSummary
            {
                ItemType = typeof(T).Name
            };

            var libraryOptions = new LibraryOptions();

            var imageProviders = GetImageProvidersInternal(
                dummy,
                libraryOptions,
                options,
                new ImageProviderFilter(new ImageRefreshOptions(new DirectoryService(_fileSystem)), true)).ToList();

            var pluginList = summary.Plugins.ToList();

            AddMetadataPlugins(pluginList, dummy, libraryOptions, options);
            AddImagePlugins(pluginList, imageProviders);

            // Subtitle fetchers
            var subtitleProviders = _subtitleManager.GetSupportedProviders(dummy);
            pluginList.AddRange(subtitleProviders.Select(i => new MetadataPlugin
            {
                Name = i.Name,
                Type = MetadataPluginType.SubtitleFetcher
            }));

            // Lyric fetchers
            var lyricProviders = _lyricManager.GetSupportedProviders(dummy);
            pluginList.AddRange(lyricProviders.Select(i => new MetadataPlugin
            {
                Name = i.Name,
                Type = MetadataPluginType.LyricFetcher
            }));

            // Media segment providers
            var mediaSegmentProviders = _mediaSegmentManager.GetSupportedProviders(dummy);
            pluginList.AddRange(mediaSegmentProviders.Select(i => new MetadataPlugin
            {
                Name = i.Name,
                Type = MetadataPluginType.MediaSegmentProvider
            }));

            // Similar items providers
            var similarItemsProviders = _similarItemsManager.GetSimilarItemsProviders<T>();
            pluginList.AddRange(similarItemsProviders.Select(i => new MetadataPlugin
            {
                Name = i.Name,
                Type = i.Type
            }));

            summary.Plugins = pluginList.ToArray();

            var supportedImageTypes = imageProviders.OfType<IRemoteImageProvider>()
                .SelectMany(i => i.GetSupportedImages(dummy))
                .ToList();

            supportedImageTypes.AddRange(imageProviders.OfType<IDynamicImageProvider>()
                .SelectMany(i => i.GetSupportedImages(dummy)));

            summary.SupportedImageTypes = supportedImageTypes.Distinct().ToArray();

            return summary;
        }

        private void AddMetadataPlugins<T>(List<MetadataPlugin> list, T item, LibraryOptions libraryOptions, MetadataOptions options)
            where T : BaseItem
        {
            var libraryPath = GetLibraryPathForItem(item);
            var providers = GetMetadataProvidersInternal<T>(item, new MetadataProviderQuery(libraryOptions, options, true, true, libraryPath)).ToList();

            // Locals
            list.AddRange(providers.Where(i => i is ILocalMetadataProvider).Select(i => new MetadataPlugin
            {
                Name = i.Name,
                Type = MetadataPluginType.LocalMetadataProvider
            }));

            // Fetchers
            list.AddRange(providers.Where(i => i is IRemoteMetadataProvider).Select(i => new MetadataPlugin
            {
                Name = i.Name,
                Type = MetadataPluginType.MetadataFetcher
            }));

            // Savers
            list.AddRange(_savers.Where(i => IsSaverEnabledForItem(i, item, new SaverFilter(libraryOptions, ItemUpdateType.MetadataEdit, true))).OrderBy(i => i.Name).Select(i => new MetadataPlugin
            {
                Name = i.Name,
                Type = MetadataPluginType.MetadataSaver
            }));
        }

        private void AddImagePlugins(List<MetadataPlugin> list, List<IImageProvider> imageProviders)
        {
            // Locals
            list.AddRange(imageProviders.Where(i => i is ILocalImageProvider).Select(i => new MetadataPlugin
            {
                Name = i.Name,
                Type = MetadataPluginType.LocalImageProvider
            }));

            // Fetchers
            list.AddRange(imageProviders.Where(i => i is IDynamicImageProvider || (i is IRemoteImageProvider)).Select(i => new MetadataPlugin
            {
                Name = i.Name,
                Type = MetadataPluginType.ImageFetcher
            }));
        }

        /// <inheritdoc/>
        public MetadataOptions GetMetadataOptions(BaseItem item)
            => _configurationManager.GetMetadataOptionsForType(item.GetType().Name) ?? new MetadataOptions();

        /// <inheritdoc/>
        public Task SaveMetadataAsync(BaseItem item, ItemUpdateType updateType)
            => SaveMetadataAsync(item, updateType, _savers);

        /// <inheritdoc/>
        public Task SaveMetadataAsync(BaseItem item, ItemUpdateType updateType, IEnumerable<string> savers)
            => SaveMetadataAsync(item, updateType, _savers.Where(i => savers.Contains(i.Name, StringComparison.OrdinalIgnoreCase)));

        /// <summary>
        /// Saves the metadata.
        /// </summary>
        /// <param name="item">The item.</param>
        /// <param name="updateType">Type of the update.</param>
        /// <param name="savers">The savers.</param>
        private async Task SaveMetadataAsync(BaseItem item, ItemUpdateType updateType, IEnumerable<IMetadataSaver> savers)
        {
            var libraryOptions = _libraryManager.GetLibraryOptions(item);
            var applicableSavers = savers.Where(i => IsSaverEnabledForItem(i, item, new SaverFilter(libraryOptions, updateType, false))).ToList();
            if (applicableSavers.Count == 0)
            {
                return;
            }

            foreach (var saver in applicableSavers)
            {
                _logger.LogDebug("Saving {Item} to {Saver}", item.Path ?? item.Name, saver.Name);

                if (await SaveWithSaverAsync(item, saver).ConfigureAwait(false))
                {
                    continue;
                }
            }
        }

        private async Task<bool> SaveWithSaverAsync(BaseItem item, IMetadataSaver saver)
        {
            if (saver is IMetadataFileSaver fileSaver)
            {
                string path;

                try
                {
                    path = fileSaver.GetSavePath(item);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error in {Saver} GetSavePath", saver.Name);
                    return true;
                }

                try
                {
                    _libraryMonitor.ReportFileSystemChangeBeginning(path);
                    await saver.SaveAsync(item, CancellationToken.None).ConfigureAwait(false);
                    item.DateLastSaved = DateTime.UtcNow;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error in metadata saver");
                }
                finally
                {
                    _libraryMonitor.ReportFileSystemChangeComplete(path, false);
                }
            }
            else
            {
                try
                {
                    await saver.SaveAsync(item, CancellationToken.None).ConfigureAwait(false);
                    item.DateLastSaved = DateTime.UtcNow;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error in metadata saver");
                }
            }

            return false;
        }

        /// <summary>
        /// Determines whether [is saver enabled for item] [the specified saver].
        /// </summary>
        private bool IsSaverEnabledForItem(IMetadataSaver saver, BaseItem item, SaverFilter filter)
        {
            var options = GetMetadataOptions(item);

            try
            {
                if (!saver.IsEnabledFor(item, filter.UpdateType))
                {
                    return false;
                }

                if (!filter.IncludeDisabled)
                {
                    if (filter.LibraryOptions.MetadataSavers is null)
                    {
                        if (options.DisabledMetadataSavers.Contains(saver.Name, StringComparison.OrdinalIgnoreCase))
                        {
                            return false;
                        }

                        if (IsLocalSaveDisabledFor(saver, item, filter.UpdateType))
                        {
                            return false;
                        }
                    }
                    else if (IsMissingFromLibrarySavers(filter.LibraryOptions.MetadataSavers, saver))
                    {
                        return false;
                    }
                }

                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in {Saver}.IsEnabledFor", saver.Name);
                return false;
            }
        }

        private static bool IsMissingFromLibrarySavers(string[] metadataSavers, IMetadataSaver saver)
        {
            if (!metadataSavers.Contains(saver.Name, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return false;
        }

        private static bool IsLocalSaveDisabledFor(IMetadataSaver saver, BaseItem item, ItemUpdateType updateType)
        {
            if (!item.IsSaveLocalMetadataEnabled())
            {
                if (updateType >= ItemUpdateType.MetadataEdit)
                {
                    // Manual edit occurred
                    // Even if save local is off, save locally anyway if the metadata file already exists
                    if (saver is not IMetadataFileSaver fileSaver || !File.Exists(fileSaver.GetSavePath(item)))
                    {
                        return true;
                    }
                }
                else
                {
                    // Manual edit did not occur
                    // Since local metadata saving is disabled, consider it disabled
                    return true;
                }
            }

            return false;
        }

        /// <inheritdoc/>
        public Task<IEnumerable<RemoteSearchResult>> GetRemoteSearchResults<TItemType, TLookupType>(RemoteSearchQuery<TLookupType> searchInfo, CancellationToken cancellationToken)
            where TItemType : BaseItem, new()
            where TLookupType : ItemLookupInfo
        {
            BaseItem? referenceItem = null;

            if (!searchInfo.ItemId.IsEmpty())
            {
                referenceItem = _libraryManager.GetItemById(searchInfo.ItemId);
            }

            return GetRemoteSearchResults<TItemType, TLookupType>(searchInfo, referenceItem, cancellationToken);
        }

        private async Task<IEnumerable<RemoteSearchResult>> GetRemoteSearchResults<TItemType, TLookupType>(RemoteSearchQuery<TLookupType> searchInfo, BaseItem? referenceItem, CancellationToken cancellationToken)
            where TItemType : BaseItem, new()
            where TLookupType : ItemLookupInfo
        {
            LibraryOptions libraryOptions;

            if (referenceItem is null)
            {
                // Give it a dummy path just so that it looks like a file system item
                var dummy = new TItemType
                {
                    Path = Path.Combine(_appPaths.InternalMetadataPath, "dummy"),
                    ParentId = Guid.NewGuid()
                };

                dummy.SetParent(new Folder());

                referenceItem = dummy;
                libraryOptions = new LibraryOptions();
            }
            else
            {
                libraryOptions = _libraryManager.GetLibraryOptions(referenceItem);
            }

            var options = GetMetadataOptions(referenceItem);
            var libraryPath = GetLibraryPathForItem(referenceItem);
            var providers = GetMetadataProvidersInternal<TItemType>(referenceItem, new MetadataProviderQuery(libraryOptions, options, searchInfo.IncludeDisabledProviders, false, libraryPath))
                .OfType<IRemoteSearchProvider<TLookupType>>();

            if (!string.IsNullOrEmpty(searchInfo.SearchProviderName))
            {
                providers = providers.Where(i => string.Equals(i.Name, searchInfo.SearchProviderName, StringComparison.OrdinalIgnoreCase));
            }

            if (string.IsNullOrWhiteSpace(searchInfo.SearchInfo.MetadataLanguage))
            {
                searchInfo.SearchInfo.MetadataLanguage = _configurationManager.Configuration.PreferredMetadataLanguage;
            }

            if (string.IsNullOrWhiteSpace(searchInfo.SearchInfo.MetadataCountryCode))
            {
                searchInfo.SearchInfo.MetadataCountryCode = _configurationManager.Configuration.MetadataCountryCode;
            }

            var resultList = new List<RemoteSearchResult>();

            foreach (var provider in providers)
            {
                try
                {
                    var results = await provider.GetSearchResults(searchInfo.SearchInfo, cancellationToken).ConfigureAwait(false);

                    AddOrMergeSearchResults(resultList, results, provider);
                }
#pragma warning disable CA1031 // do not catch general exception types
                catch (Exception ex)
#pragma warning restore CA1031 // do not catch general exception types
                {
                    _logger.LogError(ex, "Provider {ProviderName} failed to retrieve search results", provider.Name);
                }
            }

            return resultList;
        }

        private static void AddOrMergeSearchResults(List<RemoteSearchResult> resultList, IEnumerable<RemoteSearchResult> results, IRemoteSearchProvider provider)
        {
            foreach (var result in results)
            {
                result.SearchProviderName = provider.Name;

                var existingMatch = resultList.FirstOrDefault(i => i.ProviderIds.Any(p => string.Equals(result.GetProviderId(p.Key), p.Value, StringComparison.OrdinalIgnoreCase)));

                if (existingMatch is null)
                {
                    resultList.Add(result);
                }
                else
                {
                    MergeIntoExistingMatch(existingMatch, result);
                }
            }
        }

        private static void MergeIntoExistingMatch(RemoteSearchResult existingMatch, RemoteSearchResult result)
        {
            foreach (var providerId in result.ProviderIds)
            {
                existingMatch.ProviderIds.TryAdd(providerId.Key, providerId.Value);
            }

            if (string.IsNullOrWhiteSpace(existingMatch.ImageUrl))
            {
                existingMatch.ImageUrl = result.ImageUrl;
            }
        }

        private IEnumerable<IExternalId> GetExternalIds(IHasProviderIds item)
        {
            return _externalIds.Where(i =>
            {
                try
                {
                    return i.Supports(item);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error in {Type}.Supports", i.GetType().Name);
                    return false;
                }
            });
        }

        /// <inheritdoc/>
        public IEnumerable<ExternalUrl> GetExternalUrls(BaseItem item)
        {
            return _externalUrlProviders
                .SelectMany(p => p
                    .GetExternalUrls(item)
                    .Select(externalUrl => new ExternalUrl { Name = p.Name, Url = externalUrl }));
        }

        /// <inheritdoc/>
        public IEnumerable<ExternalIdInfo> GetExternalIdInfos(IHasProviderIds item)
        {
            return GetExternalIds(item)
                .Select(i => new ExternalIdInfo(
                    name: i.ProviderName,
                    key: i.Key,
                    type: i.Type));
        }

        /// <inheritdoc/>
        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        /// <summary>
        /// Releases unmanaged and optionally managed resources.
        /// </summary>
        /// <param name="disposing"><c>true</c> to release both managed and unmanaged resources; <c>false</c> to release only unmanaged resources.</param>
        protected virtual void Dispose(bool disposing)
        {
            if (_disposed)
            {
                return;
            }

            if (disposing)
            {
                CollectionFolder.LibraryOptionsUpdated -= OnLibraryOptionsUpdated;
                _configurationManager.ConfigurationUpdated -= OnConfigurationUpdated;

                if (!_disposeCancellationTokenSource.IsCancellationRequested)
                {
                    _disposeCancellationTokenSource.Cancel();
                }

                _disposeCancellationTokenSource.Dispose();
                _imageSaveLock.Dispose();
            }

            _disposed = true;
        }

        private void OnLibraryOptionsUpdated(object? sender, LibraryOptionsUpdatedEventArgs e)
        {
            var keysToRemove = _metadataProviderCache.Keys
                .Where(k => string.Equals(k.LibraryPath, e.LibraryPath, StringComparison.Ordinal))
                .ToList();

            foreach (var key in keysToRemove)
            {
                _metadataProviderCache.TryRemove(key, out _);
            }

            _logger.LogDebug("Invalidated metadata provider cache for library: {LibraryPath}", e.LibraryPath);
        }

        private void OnConfigurationUpdated(object? sender, EventArgs e)
        {
            ClearMetadataProviderCache();
        }

        internal void ClearMetadataProviderCache()
        {
            _metadataProviderCache.Clear();
            _logger.LogDebug("Cleared entire metadata provider cache");
        }

        /// <summary>
        /// Cache key for metadata provider lookups.
        /// </summary>
        /// <param name="LibraryPath">The path of the collection folder providing the library options.</param>
        /// <param name="ItemTypeName">The item type name.</param>
        /// <param name="IncludeDisabled">Whether to include disabled providers.</param>
        /// <param name="ForceEnableInternetMetadata">Whether internet metadata is force-enabled.</param>
        private readonly record struct MetadataProviderCacheKey(
            string LibraryPath,
            string ItemTypeName,
            bool IncludeDisabled,
            bool ForceEnableInternetMetadata);

        /// <summary>
        /// What a metadata saver is checked against: the library options, the type of the update and whether disabled savers count.
        /// </summary>
        /// <param name="LibraryOptions">The library options.</param>
        /// <param name="UpdateType">The type of the update.</param>
        /// <param name="IncludeDisabled">Whether to include disabled savers.</param>
        private readonly record struct SaverFilter(LibraryOptions LibraryOptions, ItemUpdateType UpdateType, bool IncludeDisabled);

        /// <summary>
        /// Whether disabled providers are included and whether internet metadata is force-enabled.
        /// </summary>
        /// <param name="IncludeDisabled">Whether to include disabled providers.</param>
        /// <param name="ForceEnableInternetMetadata">Whether internet metadata is force-enabled.</param>
        private readonly record struct ProviderInclusion(bool IncludeDisabled, bool ForceEnableInternetMetadata);

        /// <summary>
        /// The options a metadata provider lookup runs with.
        /// </summary>
        /// <param name="LibraryOptions">The library options.</param>
        /// <param name="GlobalMetadataOptions">The global metadata options.</param>
        /// <param name="IncludeDisabled">Whether to include disabled providers.</param>
        /// <param name="ForceEnableInternetMetadata">Whether internet metadata is force-enabled.</param>
        /// <param name="LibraryPath">The path of the collection folder providing the library options.</param>
        private readonly record struct MetadataProviderQuery(LibraryOptions LibraryOptions, MetadataOptions GlobalMetadataOptions, bool IncludeDisabled, bool ForceEnableInternetMetadata, string LibraryPath);

        /// <summary>
        /// The refresh options an image provider is checked against, and whether disabled providers count.
        /// </summary>
        /// <param name="RefreshOptions">The image refresh options.</param>
        /// <param name="IncludeDisabled">Whether to include disabled providers.</param>
        private readonly record struct ImageProviderFilter(ImageRefreshOptions RefreshOptions, bool IncludeDisabled);

        /// <summary>
        /// The language preferences and the cancellation token of a remote image request.
        /// </summary>
        /// <param name="PreferredLanguage">The preferred language.</param>
        /// <param name="IncludeAllLanguages">Whether to include all languages in results.</param>
        /// <param name="CancellationToken">The cancellation token.</param>
        private readonly record struct RemoteImageRequest(string PreferredLanguage, bool IncludeAllLanguages, CancellationToken CancellationToken);
    }
}
