using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Data.Events;
using Jellyfin.Extensions;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using Microsoft.Extensions.Logging;

namespace MediaBrowser.Providers.Manager
{
    /// <content>
    /// The refresh queue and the refresh progress of items.
    /// </content>
    public partial class ProviderManager
    {
        /// <inheritdoc/>
        public HashSet<Guid> GetRefreshQueue()
        {
            lock (_refreshQueueLock)
            {
                return _refreshQueue.UnorderedItems.Select(x => x.Element.ItemId).ToHashSet();
            }
        }

        /// <inheritdoc/>
        public void OnRefreshStart(BaseItem item)
        {
            _logger.LogDebug("OnRefreshStart {Item:N}", item.Id);
            _activeRefreshes[item.Id] = 0;
            try
            {
                RefreshStarted?.Invoke(this, new GenericEventArgs<BaseItem>(item));
            }
            catch (Exception ex)
            {
                // EventHandlers should never propagate exceptions, but we have little control over plugins...
                _logger.LogError(ex, "Invoking {RefreshEvent} event handlers failed", nameof(RefreshStarted));
            }
        }

        /// <inheritdoc/>
        public void OnRefreshComplete(BaseItem item)
        {
            _logger.LogDebug("OnRefreshComplete {Item:N}", item.Id);
            _activeRefreshes.TryRemove(item.Id, out _);

            try
            {
                RefreshCompleted?.Invoke(this, new GenericEventArgs<BaseItem>(item));
            }
            catch (Exception ex)
            {
                // EventHandlers should never propagate exceptions, but we have little control over plugins...
                _logger.LogError(ex, "Invoking {RefreshEvent} event handlers failed", nameof(RefreshCompleted));
            }
        }

        /// <inheritdoc/>
        public double? GetRefreshProgress(Guid id)
        {
            if (_activeRefreshes.TryGetValue(id, out double value))
            {
                return value;
            }

            return null;
        }

        /// <inheritdoc/>
        public void OnRefreshProgress(BaseItem item, double progress)
        {
            var id = item.Id;
            _logger.LogDebug("OnRefreshProgress {Id:N} {Progress}", id, progress);

            if (IsProgressUpdateRejected(id, progress))
            {
                // Item isn't currently refreshing, or update was received out-of-order, so don't trigger event.
                return;
            }

            try
            {
                RefreshProgress?.Invoke(this, new GenericEventArgs<Tuple<BaseItem, double>>(new Tuple<BaseItem, double>(item, progress)));
            }
            catch (Exception ex)
            {
                // EventHandlers should never propagate exceptions, but we have little control over plugins...
                _logger.LogError(ex, "Invoking {RefreshEvent} event handlers failed", nameof(RefreshProgress));
            }
        }

        private bool IsProgressUpdateRejected(Guid id, double progress)
        {
            return !_activeRefreshes.TryGetValue(id, out var current)
                || progress <= current
                || !_activeRefreshes.TryUpdate(id, progress, current);
        }

        /// <inheritdoc/>
        public void QueueRefresh(Guid itemId, MetadataRefreshOptions options, RefreshPriority priority)
        {
            if (itemId.IsEmpty())
            {
                throw new ArgumentException("Guid can't be empty", nameof(itemId));
            }

            if (_disposed)
            {
                return;
            }

            // PriorityQueue is not thread safe and the processor dequeues concurrently, so every
            // touch of the queue takes the lock.
            lock (_refreshQueueLock)
            {
                _refreshQueue.Enqueue((itemId, options), priority);

                if (_isProcessingRefreshQueue)
                {
                    return;
                }

                _isProcessingRefreshQueue = true;
            }

            Task.Run(StartProcessingRefreshQueue);
        }

        private async Task StartProcessingRefreshQueue()
        {
            var libraryManager = _libraryManager;

            if (_disposed)
            {
                lock (_refreshQueueLock)
                {
                    _isProcessingRefreshQueue = false;
                }

                return;
            }

            var cancellationToken = _disposeCancellationTokenSource.Token;

            libraryManager.ClearIgnoreRuleCache();

            while (true)
            {
                (Guid ItemId, MetadataRefreshOptions RefreshOptions) refreshItem;

                // Dequeueing and standing down happen under one lock, otherwise a refresh queued
                // just after the queue ran dry would see a processor that has already stopped.
                lock (_refreshQueueLock)
                {
                    if (IsStopRequested(cancellationToken)
                        || !_refreshQueue.TryDequeue(out refreshItem, out _))
                    {
                        _isProcessingRefreshQueue = false;
                        break;
                    }
                }

                if (await RefreshQueuedItem(libraryManager, refreshItem, cancellationToken).ConfigureAwait(false))
                {
                    continue;
                }
            }

            if (!_disposed)
            {
                libraryManager.ClearIgnoreRuleCache();
            }
        }

        private async Task<bool> RefreshQueuedItem(ILibraryManager libraryManager, (Guid ItemId, MetadataRefreshOptions RefreshOptions) refreshItem, CancellationToken cancellationToken)
        {
            try
            {
                var item = libraryManager.GetItemById(refreshItem.ItemId);
                if (item is null)
                {
                    return true;
                }

                var task = item is MusicArtist artist
                    ? RefreshArtist(artist, refreshItem.RefreshOptions, cancellationToken)
                    : RefreshItem(item, refreshItem.RefreshOptions, cancellationToken);

                await task.ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // Shutting down: the next pass sees the token and stands the processor down.
                return true;
            }
            catch (Exception ex)
            {
                // Includes a provider that cancelled for its own reasons, such as an HTTP
                // timeout, which must not stop the queue draining.
                _logger.LogError(ex, "Error refreshing item");
            }

            return false;
        }

        private bool IsStopRequested(CancellationToken cancellationToken)
        {
            return _disposed
                || cancellationToken.IsCancellationRequested;
        }

        private async Task RefreshItem(BaseItem item, MetadataRefreshOptions options, CancellationToken cancellationToken)
        {
            await item.RefreshMetadata(options, cancellationToken).ConfigureAwait(false);

            // Collection folders don't validate their children so we'll have to simulate that here
            switch (item)
            {
                case CollectionFolder collectionFolder:
                    await RefreshCollectionFolderChildren(options, collectionFolder, cancellationToken).ConfigureAwait(false);
                    break;
                case Folder folder:
                    await folder.ValidateChildren(new Progress<double>(), options, cancellationToken: cancellationToken).ConfigureAwait(false);
                    break;
            }
        }

        private async Task RefreshCollectionFolderChildren(MetadataRefreshOptions options, CollectionFolder collectionFolder, CancellationToken cancellationToken)
        {
            foreach (var child in collectionFolder.GetPhysicalFolders())
            {
                await child.RefreshMetadata(options, cancellationToken).ConfigureAwait(false);

                await child.ValidateChildren(new Progress<double>(), options, cancellationToken: cancellationToken).ConfigureAwait(false);
            }
        }

        private async Task RefreshArtist(MusicArtist item, MetadataRefreshOptions options, CancellationToken cancellationToken)
        {
            var albums = _libraryManager
                .GetItemList(new InternalItemsQuery
                {
                    IncludeItemTypes = new[] { BaseItemKind.MusicAlbum },
                    ArtistIds = new[] { item.Id },
                    DtoOptions = new DtoOptions(false)
                    {
                        EnableImages = false
                    }
                })
                .OfType<MusicAlbum>();

            var musicArtists = albums
                .Select(i => i.MusicArtist)
                .Where(i => i is not null)
                .Distinct();

            var musicArtistRefreshTasks = musicArtists.Select(i => i.ValidateChildren(new Progress<double>(), options, true, false, cancellationToken));

            await Task.WhenAll(musicArtistRefreshTasks).ConfigureAwait(false);

            try
            {
                await item.RefreshMetadata(options, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error refreshing library");
            }
        }

        /// <inheritdoc/>
        public Task RefreshFullItem(BaseItem item, MetadataRefreshOptions options, CancellationToken cancellationToken)
        {
            return RefreshItem(item, options, cancellationToken);
        }
    }
}
