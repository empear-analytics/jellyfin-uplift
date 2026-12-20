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
        /// <summary>
        /// Refreshes owned items such as trailers, theme videos, special features, etc.
        /// Returns true or false indicating if changes were found.
        /// </summary>
        /// <param name="options">The metadata refresh options.</param>
        /// <param name="fileSystemChildren">The list of filesystem children.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns><c>true</c> if any items have changed, else <c>false</c>.</returns>
        protected virtual async Task<bool> RefreshedOwnedItems(MetadataRefreshOptions options, IReadOnlyList<FileSystemMetadata> fileSystemChildren, CancellationToken cancellationToken)
        {
            if (!SearchesContainingFolderForExtras)
            {
                return false;
            }

            if (IsOwnedByExtrasSearchingContainer())
            {
                return false;
            }

            return await RefreshExtras(this, options, fileSystemChildren, cancellationToken).ConfigureAwait(false);
        }

        private bool IsOwnedByExtrasSearchingContainer()
        {
            return GetParent() is Folder container
                && container.SearchesContainingFolderForExtras
                && string.Equals(container.Path, ContainingFolderPath, StringComparison.OrdinalIgnoreCase);
        }

        protected virtual FileSystemMetadata[] GetFileSystemChildren(IDirectoryService directoryService)
        {
            return directoryService.GetFileSystemEntries(ContainingFolderPath);
        }

        private async Task<bool> RefreshExtras(BaseItem item, MetadataRefreshOptions options, IReadOnlyList<FileSystemMetadata> fileSystemChildren, CancellationToken cancellationToken)
        {
            // An extra is owned by the version it is named after, so all of them are maintained together.
            var currentExtras = LibraryManager.GetItemList(new InternalItemsQuery()
            {
                OwnerIds = item.GetOwnedVersionIds()
            }).Where(e => e.ExtraType.HasValue).ToList();

            var currentExtraIds = currentExtras.Select(e => e.Id).ToArray();

            // Snapshot the persisted names before resolving, as FindExtras corrects the name on the
            // items it hands back and may well hand back these very instances.
            var currentExtraNames = new Dictionary<Guid, string>();
            foreach (var extra in currentExtras)
            {
                currentExtraNames[extra.Id] = extra.Name;
            }

            var extras = LibraryManager.FindExtras(item, fileSystemChildren, options.DirectoryService).ToArray();
            var newExtraIds = Array.ConvertAll(extras, x => x.Id);

            var renamedExtraIds = extras
                .Where(e => currentExtraNames.TryGetValue(e.Id, out var oldName) && !string.Equals(oldName, e.Name, StringComparison.Ordinal))
                .Select(e => e.Id)
                .ToHashSet();

            var extrasChanged = !currentExtraIds.OrderBy(x => x).SequenceEqual(newExtraIds.OrderBy(x => x));

            if (IsExtrasRefreshSkippable(extrasChanged, renamedExtraIds, options))
            {
                // The owner's dates may only have become known after its extras were created, so keep
                // them in sync even when there is nothing to refresh.
                await SyncExtraDates(item, currentExtras, cancellationToken).ConfigureAwait(false);

                return false;
            }

            var tasks = extras.Select(i =>
            {
                var ownerId = item.GetOwnerIdForExtra(i);
                var subOptions = new MetadataRefreshOptions(options);
                if (RequiresForcedSave(i, ownerId, renamedExtraIds))
                {
                    subOptions.ForceSave = true;
                }

                i.OwnerId = ownerId;
                i.ParentId = Guid.Empty;

                return RefreshMetadataForOwnedItem(i, true, subOptions, cancellationToken);
            });

            DeleteRemovedExtras(currentExtraIds, newExtraIds);

            await Task.WhenAll(tasks).ConfigureAwait(false);

            return true;
        }

        private static bool IsExtrasRefreshSkippable(bool extrasChanged, HashSet<Guid> renamedExtraIds, MetadataRefreshOptions options)
        {
            return !extrasChanged && renamedExtraIds.Count == 0 && !options.ReplaceAllMetadata && options.MetadataRefreshMode != MetadataRefreshMode.FullRefresh;
        }

        private static bool RequiresForcedSave(BaseItem extra, Guid ownerId, HashSet<Guid> renamedExtraIds)
        {
            return !extra.OwnerId.Equals(ownerId) || !extra.ParentId.IsEmpty() || renamedExtraIds.Contains(extra.Id);
        }

        private static async Task SyncExtraDates(BaseItem item, List<BaseItem> currentExtras, CancellationToken cancellationToken)
        {
            foreach (var extra in currentExtras)
            {
                if (extra.ExtraType is not null && InheritDatesFromOwner(item, extra))
                {
                    await extra.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, cancellationToken).ConfigureAwait(false);
                }
            }
        }

        private static void DeleteRemovedExtras(Guid[] currentExtraIds, Guid[] newExtraIds)
        {
            var removedExtraIds = currentExtraIds.Where(e => !newExtraIds.Contains(e)).ToArray();
            if (removedExtraIds.Length > 0)
            {
                var removedExtras = LibraryManager.GetItemList(new InternalItemsQuery()
                {
                    ItemIds = removedExtraIds
                });
                foreach (var removedExtra in removedExtras)
                {
                    // Only delete items that are actual extras (have ExtraType set)
                    // Items with OwnerId but no ExtraType might be alternate versions, not extras
                    if (removedExtra.ExtraType.HasValue)
                    {
                        LibraryManager.DeleteItem(removedExtra, new DeleteOptions()
                        {
                            DeleteFileLocation = false
                        });
                    }
                }
            }
        }

        /// <summary>
        /// Applies the owner's premiere date and production year to an owned item, returning whether anything changed.
        /// </summary>
        /// <param name="owner">The owner.</param>
        /// <param name="ownedItem">The owned item.</param>
        /// <returns><c>true</c> if the owned item was changed, else <c>false</c>.</returns>
        internal static bool InheritDatesFromOwner(BaseItem owner, BaseItem ownedItem)
        {
            // Extras have no release date of their own, so the owner's is authoritative.
            var changed = false;

            if (owner.ProductionYear is not null && ownedItem.ProductionYear != owner.ProductionYear)
            {
                ownedItem.ProductionYear = owner.ProductionYear;
                changed = true;
            }

            if (owner.PremiereDate is not null && ownedItem.PremiereDate != owner.PremiereDate)
            {
                ownedItem.PremiereDate = owner.PremiereDate;
                changed = true;
            }

            return changed;
        }

        protected async Task RefreshMetadataForOwnedItem(BaseItem ownedItem, bool copyTitleMetadata, MetadataRefreshOptions options, CancellationToken cancellationToken)
        {
            var newOptions = new MetadataRefreshOptions(options)
            {
                SearchResult = null
            };

            var item = this;

            if (copyTitleMetadata)
            {
                // Take some data from the main item, for querying purposes
                CopyOwnerListMetadata(item, ownedItem, newOptions);
                CopyOwnerRatingMetadata(item, ownedItem, newOptions);

                if (InheritDatesFromOwner(item, ownedItem))
                {
                    newOptions.ForceSave = true;
                }
            }

            await ownedItem.RefreshMetadata(newOptions, cancellationToken).ConfigureAwait(false);
        }

        private static void CopyOwnerListMetadata(BaseItem item, BaseItem ownedItem, MetadataRefreshOptions newOptions)
        {
            if (!item.Genres.SequenceEqual(ownedItem.Genres, StringComparer.Ordinal))
            {
                newOptions.ForceSave = true;
                ownedItem.Genres = item.Genres;
            }

            if (!item.Studios.SequenceEqual(ownedItem.Studios, StringComparer.Ordinal))
            {
                newOptions.ForceSave = true;
                ownedItem.Studios = item.Studios;
            }

            if (!item.ProductionLocations.SequenceEqual(ownedItem.ProductionLocations, StringComparer.Ordinal))
            {
                newOptions.ForceSave = true;
                ownedItem.ProductionLocations = item.ProductionLocations;
            }
        }

        private static void CopyOwnerRatingMetadata(BaseItem item, BaseItem ownedItem, MetadataRefreshOptions newOptions)
        {
            if (item.CommunityRating != ownedItem.CommunityRating)
            {
                ownedItem.CommunityRating = item.CommunityRating;
                newOptions.ForceSave = true;
            }

            if (item.CriticRating != ownedItem.CriticRating)
            {
                ownedItem.CriticRating = item.CriticRating;
                newOptions.ForceSave = true;
            }

            if (!string.Equals(item.Overview, ownedItem.Overview, StringComparison.Ordinal))
            {
                ownedItem.Overview = item.Overview;
                newOptions.ForceSave = true;
            }

            if (!string.Equals(item.OfficialRating, ownedItem.OfficialRating, StringComparison.Ordinal))
            {
                ownedItem.OfficialRating = item.OfficialRating;
                newOptions.ForceSave = true;
            }

            if (!string.Equals(item.CustomRating, ownedItem.CustomRating, StringComparison.Ordinal))
            {
                ownedItem.CustomRating = item.CustomRating;
                newOptions.ForceSave = true;
            }
        }

        protected async Task RefreshMetadataForOwnedVideo(MetadataRefreshOptions options, bool copyTitleMetadata, string path, CancellationToken cancellationToken)
        {
            var newOptions = new MetadataRefreshOptions(options)
            {
                SearchResult = null
            };

            var id = LibraryManager.GetNewItemId(path, typeof(Video));

            // Try to retrieve it from the db. If we don't find it, use the resolved version
            if (LibraryManager.GetItemById(id) is not Video video)
            {
                video = LibraryManager.ResolvePath(FileSystem.GetFileSystemInfo(path)) as Video;

                newOptions.ForceSave = true;
            }

            if (video is null)
            {
                return;
            }

            if (video.OwnerId.IsEmpty())
            {
                video.OwnerId = Id;
            }

            await RefreshMetadataForOwnedItem(video, copyTitleMetadata, newOptions, cancellationToken).ConfigureAwait(false);
        }

        public IReadOnlyList<BaseItem> GetThemeSongs(User user = null)
        {
            return GetThemeSongs(user, Array.Empty<(ItemSortBy, SortOrder)>());
        }

        public IReadOnlyList<BaseItem> GetThemeSongs(User user, IEnumerable<(ItemSortBy SortBy, SortOrder SortOrder)> orderBy)
        {
            return LibraryManager.Sort(GetExtras(user).Where(e => e.ExtraType == Model.Entities.ExtraType.ThemeSong), user, orderBy).ToArray();
        }

        public IReadOnlyList<BaseItem> GetThemeVideos(User user = null)
        {
            return GetThemeVideos(user, Array.Empty<(ItemSortBy, SortOrder)>());
        }

        public IReadOnlyList<BaseItem> GetThemeVideos(User user, IEnumerable<(ItemSortBy SortBy, SortOrder SortOrder)> orderBy)
        {
            return LibraryManager.Sort(GetExtras(user).Where(e => e.ExtraType == Model.Entities.ExtraType.ThemeVideo), user, orderBy).ToArray();
        }

        /// <summary>
        /// Gets the ids of the items whose owned extras belong to this item.
        /// </summary>
        /// <returns>An array containing the owner ids.</returns>
        protected virtual Guid[] GetExtraOwnerIds()
        {
            return [Id];
        }

        /// <summary>
        /// Gets the ids of this item and the versions of it whose extras it maintains.
        /// </summary>
        /// <returns>An array containing the version ids.</returns>
        protected virtual Guid[] GetOwnedVersionIds()
        {
            return [Id];
        }

        /// <summary>
        /// Gets the id of the version an extra belongs to.
        /// </summary>
        /// <param name="extra">The extra.</param>
        /// <returns>The id of the owning version.</returns>
        protected virtual Guid GetOwnerIdForExtra(BaseItem extra)
        {
            return Id;
        }

        /// <summary>
        /// Get all extras associated with this item, sorted by <see cref="SortName"/>.
        /// </summary>
        /// <param name="user">The user to apply parental restrictions for, or <c>null</c> to skip restriction checks.</param>
        /// <returns>An enumerable containing the items.</returns>
        public IEnumerable<BaseItem> GetExtras(User user = null)
        {
            return LibraryManager.GetItemList(new InternalItemsQuery(user)
            {
                OwnerIds = GetExtraOwnerIds(),
                OrderBy = [(ItemSortBy.SortName, SortOrder.Ascending)]
            });
        }

        /// <summary>
        /// Get all extras with specific types that are associated with this item.
        /// </summary>
        /// <param name="extraTypes">The types of extras to retrieve.</param>
        /// <param name="user">The user to apply parental restrictions for, or <c>null</c> to skip restriction checks.</param>
        /// <returns>An enumerable containing the extras.</returns>
        public IEnumerable<BaseItem> GetExtras(IReadOnlyCollection<ExtraType> extraTypes, User user = null)
        {
            return LibraryManager.GetItemList(new InternalItemsQuery(user)
            {
                OwnerIds = GetExtraOwnerIds(),
                ExtraTypes = extraTypes.ToArray(),
                OrderBy = [(ItemSortBy.SortName, SortOrder.Ascending)]
            });
        }
    }
}
