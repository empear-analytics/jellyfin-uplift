#nullable disable

#pragma warning disable CA1002, CA1721, CA1819, CS1591

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Security;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using J2N.Collections.Generic.Extensions;
using Jellyfin.Data;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Extensions;
using MediaBrowser.Controller.Channels;
using MediaBrowser.Controller.Collections;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.LibraryTaskScheduler;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Querying;
using Microsoft.Extensions.Logging;
using Episode = MediaBrowser.Controller.Entities.TV.Episode;
using MusicAlbum = MediaBrowser.Controller.Entities.Audio.MusicAlbum;
using Season = MediaBrowser.Controller.Entities.TV.Season;
using Series = MediaBrowser.Controller.Entities.TV.Series;

namespace MediaBrowser.Controller.Entities
{
    public partial class Folder
    {
        public Task ValidateChildren(IProgress<double> progress, CancellationToken cancellationToken)
        {
            return ValidateChildren(progress, new MetadataRefreshOptions(new DirectoryService(FileSystem)), cancellationToken: cancellationToken);
        }

        /// <summary>
        /// Validates that the children of the folder still exist.
        /// </summary>
        /// <param name="progress">The progress.</param>
        /// <param name="metadataRefreshOptions">The metadata refresh options.</param>
        /// <param name="recursive">if set to <c>true</c> [recursive].</param>
        /// <param name="allowRemoveRoot">remove item even this folder is root.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>Task.</returns>
        public Task ValidateChildren(IProgress<double> progress, MetadataRefreshOptions metadataRefreshOptions, bool recursive = true, bool allowRemoveRoot = false, CancellationToken cancellationToken = default)
        {
            Children = null; // invalidate cached children.
            return ValidateChildrenInternal(progress, recursive, true, allowRemoveRoot, metadataRefreshOptions, metadataRefreshOptions.DirectoryService, cancellationToken);
        }

        private Dictionary<Guid, BaseItem> GetActualChildrenDictionary()
        {
            var dictionary = new Dictionary<Guid, BaseItem>();

            Children = null; // invalidate cached children.
            var childrenList = GetChildrenForValidation();

            foreach (var child in childrenList)
            {
                var id = child.Id;
                if (dictionary.ContainsKey(id))
                {
                    Logger.LogError(
                        "Found folder containing items with duplicate id. Path: {Path}, Child Name: {ChildName}",
                        Path ?? Name,
                        child.Path ?? child.Name);
                }
                else
                {
                    dictionary[id] = child;
                }
            }

            return dictionary;
        }

        /// <summary>
        /// Validates the children internal.
        /// </summary>
        /// <param name="progress">The progress.</param>
        /// <param name="recursive">if set to <c>true</c> [recursive].</param>
        /// <param name="refreshChildMetadata">if set to <c>true</c> [refresh child metadata].</param>
        /// <param name="allowRemoveRoot">remove item even this folder is root.</param>
        /// <param name="refreshOptions">The refresh options.</param>
        /// <param name="directoryService">The directory service.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>Task.</returns>
        protected virtual async Task ValidateChildrenInternal(IProgress<double> progress, bool recursive, bool refreshChildMetadata, bool allowRemoveRoot, MetadataRefreshOptions refreshOptions, IDirectoryService directoryService, CancellationToken cancellationToken)
        {
            if (recursive)
            {
                ProviderManager.OnRefreshStart(this);
            }

            try
            {
                if (GetParents().Any(f => f.Id.Equals(Id)))
                {
                    throw new InvalidOperationException("Recursive datastructure detected abort processing this item.");
                }

                await ValidateChildrenInternal2(progress, recursive, refreshChildMetadata, allowRemoveRoot, refreshOptions, directoryService, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                if (recursive)
                {
                    ProviderManager.OnRefreshComplete(this);
                }

                // The subtree is done with, so stop holding it.
                ReleaseCachedChildren();
            }
        }

        private static bool IsLibraryFolderAccessible(IDirectoryService directoryService, BaseItem item, bool checkCollection)
        {
            if (IsUncheckedCollectionItem(item, checkCollection))
            {
                return true;
            }

            // For top parents i.e. Library folders, skip the validation if it's empty or inaccessible
            if (item.IsTopParent && !directoryService.IsAccessible(item.ContainingFolderPath))
            {
                Logger.LogWarning("Library folder {LibraryFolderPath} is inaccessible or empty, skipping", item.ContainingFolderPath);
                return false;
            }

            return true;
        }

        private static bool IsUncheckedCollectionItem(BaseItem item, bool checkCollection)
        {
            return !checkCollection && (item is BoxSet || string.Equals(item.FileNameWithoutExtension, "collections", StringComparison.OrdinalIgnoreCase));
        }

        private async Task ValidateChildrenInternal2(IProgress<double> progress, bool recursive, bool refreshChildMetadata, bool allowRemoveRoot, MetadataRefreshOptions refreshOptions, IDirectoryService directoryService, CancellationToken cancellationToken)
        {
            if (!IsLibraryFolderAccessible(directoryService, this, allowRemoveRoot))
            {
                return;
            }

            cancellationToken.ThrowIfCancellationRequested();

            var validChildren = new List<BaseItem>();
            var accessibleChildren = new List<BaseItem>();
            var validChildrenNeedGeneration = false;

            if (IsFileProtocol)
            {
                IEnumerable<BaseItem> nonCachedChildren;

                try
                {
                    // Finish enumeration before mutating the library. An I/O failure, including
                    // one partway through a lazy enumeration, must not look like removed files.
                    nonCachedChildren = GetNonCachedChildren(directoryService).ToArray();
                }
                catch (IOException ex)
                {
                    Logger.LogError(ex, "Error retrieving children from file system");
                    return;
                }
                catch (SecurityException ex)
                {
                    Logger.LogError(ex, "Error retrieving children from file system");
                    return;
                }
                catch (Exception ex)
                {
                    Logger.LogError(ex, "Error retrieving children");
                    return;
                }

                var fileSystemContext = new FileSystemChildrenContext(progress, recursive, directoryService, allowRemoveRoot, validChildren, accessibleChildren);
                await SyncFileSystemChildrenAsync(nonCachedChildren, fileSystemContext, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                validChildrenNeedGeneration = true;
            }

            ReportValidationProgress(progress, recursive, ProgressHelpers.UpdatedChildItems);

            cancellationToken.ThrowIfCancellationRequested();

            if (recursive)
            {
                var folder = this;
                var innerProgress = new Progress<double>(innerPercent =>
                {
                    var percent = ProgressHelpers.GetProgress(ProgressHelpers.UpdatedChildItems, ProgressHelpers.ScannedSubfolders, innerPercent);

                    progress.Report(percent);

                    ProviderManager.OnRefreshProgress(folder, percent);
                });

                if (validChildrenNeedGeneration)
                {
                    validChildren = Children.ToList();
                    validChildrenNeedGeneration = false;
                }

                await ValidateSubFolders(accessibleChildren.OfType<Folder>().ToList(), directoryService, innerProgress, cancellationToken).ConfigureAwait(false);
            }

            var metadataContext = new ChildMetadataRefreshContext(refreshChildMetadata, progress, recursive, refreshOptions, validChildrenNeedGeneration, accessibleChildren);
            validChildren = await RefreshChildrenMetadataAsync(metadataContext, validChildren, cancellationToken).ConfigureAwait(false);
        }

        private async Task<List<BaseItem>> RefreshChildrenMetadataAsync(ChildMetadataRefreshContext context, List<BaseItem> validChildren, CancellationToken cancellationToken)
        {
            if (context.RefreshChildMetadata)
            {
                ReportValidationProgress(context.Progress, context.Recursive, ProgressHelpers.ScannedSubfolders);

                var container = this as IMetadataContainer;

                var folder = this;
                var innerProgress = new Progress<double>(innerPercent =>
                {
                    var percent = ProgressHelpers.GetProgress(ProgressHelpers.ScannedSubfolders, ProgressHelpers.RefreshedMetadata, innerPercent);

                    context.Progress.Report(percent);

                    if (context.Recursive)
                    {
                        ProviderManager.OnRefreshProgress(folder, percent);
                    }
                });

                if (container is not null)
                {
                    await RefreshAllMetadataForContainer(container, context.RefreshOptions, innerProgress, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    validChildren = RegenerateValidChildren(context.ValidChildrenNeedGeneration, validChildren);

                    await RefreshMetadataRecursive(context.AccessibleChildren, context.RefreshOptions, context.Recursive, innerProgress, cancellationToken).ConfigureAwait(false);
                }
            }

            return validChildren;
        }

        private List<BaseItem> RegenerateValidChildren(bool validChildrenNeedGeneration, List<BaseItem> validChildren)
        {
            if (validChildrenNeedGeneration)
            {
                Children = null; // invalidate cached children.
                validChildren = Children.ToList();
            }

            return validChildren;
        }

        private async Task SyncFileSystemChildrenAsync(IEnumerable<BaseItem> nonCachedChildren, FileSystemChildrenContext context, CancellationToken cancellationToken)
        {
            ReportValidationProgress(context.Progress, context.Recursive, ProgressHelpers.RetrievedChildren);

            // Build a dictionary of the current children we have now by Id so we can compare quickly and easily
            var currentChildren = GetActualChildrenDictionary();

            // Create a list for our validated children
            var newItems = new List<BaseItem>();
            var actuallyRemoved = new List<BaseItem>();

            // Build a reverse path→item lookup for detecting type changes
            var currentChildrenByPath = BuildChildrenByPath(currentChildren);

            cancellationToken.ThrowIfCancellationRequested();

            var resolvedContext = new ResolvedChildrenContext(context.DirectoryService, context.AllowRemoveRoot, currentChildren, currentChildrenByPath, context.ValidChildren, context.AccessibleChildren, newItems, actuallyRemoved);
            await MergeResolvedChildrenAsync(nonCachedChildren, resolvedContext, cancellationToken).ConfigureAwait(false);

            // That's all the new and changed ones - now see if any have been removed and need cleanup
            var itemsRemoved = currentChildren.Values.Except(context.ValidChildren).ToList();

            // If it's an AggregateFolder, don't remove
            // Collect replaced primaries for deferred deletion (after CreateItems)
            var replacedPrimaries = new List<(Video OldPrimary, Video NewPrimary)>();

            // Build a set of paths that are alternate versions of valid children
            // These items should not be deleted - they're managed by their primary video
            var alternateVersionPaths = context.ValidChildren
                .OfType<Video>()
                .SelectMany(v => v.LocalAlternateVersions ?? [])
                .Where(p => !string.IsNullOrEmpty(p))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var removedContext = new RemovedChildrenContext(alternateVersionPaths, context.ValidChildren, replacedPrimaries, actuallyRemoved);
            RemoveMissingChildren(itemsRemoved, removedContext);

            if (newItems.Count > 0)
            {
                LibraryManager.CreateItems(newItems, this, cancellationToken);
            }

            // Process deferred replaced-primary deletions now that new primaries exist in DB/cache.
            // This avoids the premature promotion that would occur if DeleteItem ran before CreateItems.
            await DeleteReplacedPrimariesAsync(replacedPrimaries, cancellationToken).ConfigureAwait(false);

            // Demote old primaries that are now alternate versions of another primary.
            // This handles the case where a new file is added that becomes the new primary
            // (e.g. movie-2 added, movie-3 was primary → movie-3 needs demotion), and the case
            // where the file that takes over was already in the library and merely traded
            // places with this one — so the new primary is looked up among all valid children
            // rather than only the newly created ones.
            // Items in replacedPrimaries are excluded (already in actuallyRemoved).
            var oldPrimariesToDemote = FindOldPrimariesToDemote(itemsRemoved, actuallyRemoved, alternateVersionPaths, context.ValidChildren);

            await DemoteOldPrimariesAsync(oldPrimariesToDemote, cancellationToken).ConfigureAwait(false);

            // After removing items, reattach any detached user data to remaining children
            // that share the same user data keys (eg. same episode replaced with a new file).
            await ReattachRemovedUserDataAsync(actuallyRemoved, context.ValidChildren, cancellationToken).ConfigureAwait(false);
        }

        private void ReportValidationProgress(IProgress<double> progress, bool recursive, int progressStep)
        {
            progress.Report(progressStep);

            if (recursive)
            {
                ProviderManager.OnRefreshProgress(this, progressStep);
            }
        }

        private async Task MergeResolvedChildrenAsync(IEnumerable<BaseItem> nonCachedChildren, ResolvedChildrenContext context, CancellationToken cancellationToken)
        {
            foreach (var child in nonCachedChildren)
            {
                if (KeepInaccessibleChild(child, context))
                {
                    continue;
                }

                if (await UpdateExistingChildAsync(child, context, cancellationToken).ConfigureAwait(false))
                {
                    continue;
                }

                // Check if an existing item occupies the same path with different type/ID
                RemoveStaleItemAtPath(child, context.CurrentChildren, context.CurrentChildrenByPath, context.ActuallyRemoved);

                // Brand new item - needs to be added
                child.SetParent(this);
                context.NewItems.Add(child);
                context.ValidChildren.Add(child);
                context.AccessibleChildren.Add(child);
            }
        }

        private static bool KeepInaccessibleChild(BaseItem child, ResolvedChildrenContext context)
        {
            if (!IsLibraryFolderAccessible(context.DirectoryService, child, context.AllowRemoveRoot))
            {
                // Preserve inaccessible items so they aren't treated as removed.
                if (context.CurrentChildren.TryGetValue(child.Id, out var childrenToKeep))
                {
                    context.ValidChildren.Add(childrenToKeep);
                }

                return true;
            }

            return false;
        }

        private static async Task<bool> UpdateExistingChildAsync(BaseItem child, ResolvedChildrenContext context, CancellationToken cancellationToken)
        {
            if (context.CurrentChildren.TryGetValue(child.Id, out BaseItem currentChild))
            {
                context.ValidChildren.Add(currentChild);
                context.AccessibleChildren.Add(currentChild);

                if (currentChild.UpdateFromResolvedItem(child) > ItemUpdateType.None)
                {
                    await currentChild.UpdateToRepositoryAsync(ItemUpdateType.MetadataImport, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    // metadata is up-to-date; make sure DB has correct images dimensions and hash
                    await LibraryManager.UpdateImagesAsync(currentChild).ConfigureAwait(false);
                }

                return true;
            }

            return false;
        }

        private void RemoveMissingChildren(List<BaseItem> itemsRemoved, RemovedChildrenContext context)
        {
            if (itemsRemoved.Count > 0)
            {
                foreach (var item in itemsRemoved)
                {
                    if (IsRemovalSkipped(item, context.AlternateVersionPaths))
                    {
                        continue;
                    }

                    // Defer deletion if this primary video is being replaced by a new primary
                    // that takes over its alternates. Deleting now would trigger premature
                    // promotion inside DeleteItem and write stale paths to collection NFOs.
                    if (DeferReplacedPrimaryRemoval(item, context))
                    {
                        continue;
                    }

                    if (item.IsFileProtocol)
                    {
                        Logger.LogDebug("Removed item: {Path}", item.Path);

                        context.ActuallyRemoved.Add(item);
                        item.SetParent(null);
                        LibraryManager.DeleteItem(item, new DeleteOptions { DeleteFileLocation = false }, this, false);
                    }
                }
            }
        }

        private static bool IsRemovalSkipped(BaseItem item, HashSet<string> alternateVersionPaths)
        {
            if (!item.CanDelete())
            {
                Logger.LogDebug("Item marked as non-removable, skipping: {Path}", item.Path ?? item.Name);
                return true;
            }

            // Skip items that are alternate versions of another video
            if (item is Video video)
            {
                // Check if path is in LocalAlternateVersions of any valid child
                if (!string.IsNullOrEmpty(item.Path) && alternateVersionPaths.Contains(item.Path))
                {
                    Logger.LogDebug("Item path matches an alternate version, skipping deletion: {Path}", item.Path);
                    return true;
                }
            }

            return false;
        }

        private static bool DeferReplacedPrimaryRemoval(BaseItem item, RemovedChildrenContext context)
        {
            if (IsReplacedPrimaryCandidate(item, context, out var primaryVideo))
            {
                var newPrimary = context.ValidChildren
                    .OfType<Video>()
                    .FirstOrDefault(v => (v.LocalAlternateVersions ?? [])
                        .Any(p => (primaryVideo.LocalAlternateVersions ?? [])
                            .Any(op => string.Equals(op, p, StringComparison.OrdinalIgnoreCase))));
                if (newPrimary is not null)
                {
                    Logger.LogDebug("Deferring deletion of replaced primary: {Path}", item.Path);
                    context.ReplacedPrimaries.Add((primaryVideo, newPrimary));
                    context.ActuallyRemoved.Add(item);
                    item.SetParent(null);
                    return true;
                }
            }

            return false;
        }

        private static bool IsReplacedPrimaryCandidate(BaseItem item, RemovedChildrenContext context, out Video primaryVideo)
        {
            primaryVideo = item as Video;
            return primaryVideo is not null
                && !primaryVideo.PrimaryVersionId.HasValue
                && primaryVideo.OwnerId.IsEmpty()
                && (primaryVideo.LocalAlternateVersions ?? []).Any(p => context.AlternateVersionPaths.Contains(p));
        }

        private static Dictionary<string, BaseItem> BuildChildrenByPath(Dictionary<Guid, BaseItem> currentChildren)
        {
            var currentChildrenByPath = new Dictionary<string, BaseItem>(StringComparer.OrdinalIgnoreCase);
            foreach (var kvp in currentChildren)
            {
                if (!string.IsNullOrEmpty(kvp.Value.Path))
                {
                    currentChildrenByPath.TryAdd(kvp.Value.Path, kvp.Value);
                }
            }

            return currentChildrenByPath;
        }

        private void RemoveStaleItemAtPath(BaseItem child, Dictionary<Guid, BaseItem> currentChildren, Dictionary<string, BaseItem> currentChildrenByPath, List<BaseItem> actuallyRemoved)
        {
            if (TryGetStaleItem(child, currentChildrenByPath, out var staleItem))
            {
                Logger.LogInformation(
                    "Item type changed at {Path}: {OldType} -> {NewType}, removing stale entry",
                    child.Path,
                    staleItem.GetType().Name,
                    child.GetType().Name);

                currentChildren.Remove(staleItem.Id);
                currentChildrenByPath.Remove(child.Path);
                staleItem.SetParent(null);
                LibraryManager.DeleteItem(staleItem, new DeleteOptions { DeleteFileLocation = false }, this, false);
                actuallyRemoved.Add(staleItem);
            }
        }

        private static bool TryGetStaleItem(BaseItem child, Dictionary<string, BaseItem> currentChildrenByPath, out BaseItem staleItem)
        {
            staleItem = default;
            return !string.IsNullOrEmpty(child.Path)
                && currentChildrenByPath.TryGetValue(child.Path, out staleItem)
                && !staleItem.Id.Equals(child.Id);
        }

        private async Task DeleteReplacedPrimariesAsync(List<(Video OldPrimary, Video NewPrimary)> replacedPrimaries, CancellationToken cancellationToken)
        {
            foreach (var (oldPrimary, newPrimary) in replacedPrimaries)
            {
                Logger.LogInformation(
                    "Processing deferred deletion of replaced primary {OldName} ({OldId}), new primary {NewName} ({NewId})",
                    oldPrimary.Name,
                    oldPrimary.Id,
                    newPrimary.Name,
                    newPrimary.Id);

                await PromoteToPrimaryVersionAsync(newPrimary, cancellationToken).ConfigureAwait(false);

                // Reroute collection/playlist references from old primary to new primary
                await LibraryManager.RerouteLinkedChildReferencesAsync(oldPrimary.Id, newPrimary.Id).ConfigureAwait(false);

                // Transfer alternates from old primary to new primary
                var localAlternateIds = LibraryManager.GetLocalAlternateVersionIds(oldPrimary).ToHashSet();
                var allAlternateIds = localAlternateIds
                    .Concat(LibraryManager.GetLinkedAlternateVersions(oldPrimary).Select(v => v.Id))
                    .Distinct()
                    .ToList();

                foreach (var altId in allAlternateIds)
                {
                    if (LibraryManager.GetItemById(altId) is Video altVideo && !altVideo.Id.Equals(newPrimary.Id))
                    {
                        altVideo.SetPrimaryVersionId(newPrimary.Id);
                        altVideo.OwnerId = localAlternateIds.Contains(altVideo.Id) ? newPrimary.Id : Guid.Empty;
                        await altVideo.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, cancellationToken).ConfigureAwait(false);
                    }
                }

                // Clear alternate arrays so DeleteItem won't trigger promotion
                oldPrimary.LocalAlternateVersions = [];
                oldPrimary.LinkedAlternateVersions = [];

                // Safe to delete now — no promotion will happen
                LibraryManager.DeleteItem(oldPrimary, new DeleteOptions { DeleteFileLocation = false }, this, false);
            }
        }

        private static List<(Video OldPrimary, Video NewPrimary)> FindOldPrimariesToDemote(List<BaseItem> itemsRemoved, List<BaseItem> actuallyRemoved, HashSet<string> alternateVersionPaths, List<BaseItem> validChildren)
        {
            var oldPrimariesToDemote = new List<(Video OldPrimary, Video NewPrimary)>();
            foreach (var item in itemsRemoved.Except(actuallyRemoved))
            {
                if (IsDemotionCandidate(item, alternateVersionPaths, out var video))
                {
                    var newPrimary = validChildren
                        .OfType<Video>()
                        .FirstOrDefault(v => (v.LocalAlternateVersions ?? [])
                            .Any(p => string.Equals(p, item.Path, StringComparison.OrdinalIgnoreCase)));
                    if (newPrimary is not null)
                    {
                        oldPrimariesToDemote.Add((video, newPrimary));
                    }
                }
            }

            return oldPrimariesToDemote;
        }

        private static bool IsDemotionCandidate(BaseItem item, HashSet<string> alternateVersionPaths, out Video video)
        {
            video = item as Video;
            return video is not null
                && video.OwnerId.IsEmpty()
                && !string.IsNullOrEmpty(item.Path)
                && alternateVersionPaths.Contains(item.Path);
        }

        private async Task DemoteOldPrimariesAsync(List<(Video OldPrimary, Video NewPrimary)> oldPrimariesToDemote, CancellationToken cancellationToken)
        {
            foreach (var (oldPrimary, newPrimary) in oldPrimariesToDemote)
            {
                Logger.LogInformation(
                    "Demoting old primary {OldName} ({OldId}) to alternate of new primary {NewName} ({NewId})",
                    oldPrimary.Name,
                    oldPrimary.Id,
                    newPrimary.Name,
                    newPrimary.Id);

                await PromoteToPrimaryVersionAsync(newPrimary, cancellationToken).ConfigureAwait(false);

                // First: update old primary's alternate items to point to new primary.
                // Order matters — update alternates FIRST so they don't get orphan-deleted
                // when old primary's arrays are cleared.
                var oldLocalAlternateIds = LibraryManager.GetLocalAlternateVersionIds(oldPrimary).ToHashSet();
                var oldAlternateIds = oldLocalAlternateIds
                    .Concat(LibraryManager.GetLinkedAlternateVersions(oldPrimary).Select(v => v.Id))
                    .Distinct()
                    .ToList();

                foreach (var altId in oldAlternateIds)
                {
                    if (LibraryManager.GetItemById(altId) is Video altVideo && !altVideo.Id.Equals(newPrimary.Id))
                    {
                        altVideo.SetPrimaryVersionId(newPrimary.Id);

                        // Only a version stored next to the new primary is owned by it; one that
                        // was merged in by hand keeps its own row and must stay unowned.
                        altVideo.OwnerId = oldLocalAlternateIds.Contains(altVideo.Id) ? newPrimary.Id : Guid.Empty;
                        await altVideo.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, cancellationToken).ConfigureAwait(false);
                    }
                }

                // Then: demote old primary — clear its arrays and set it as alternate of new primary
                oldPrimary.LocalAlternateVersions = [];
                oldPrimary.LinkedAlternateVersions = [];
                oldPrimary.SetPrimaryVersionId(newPrimary.Id);
                oldPrimary.OwnerId = newPrimary.Id;
                await oldPrimary.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, cancellationToken).ConfigureAwait(false);

                // Re-route playlist/collection references from old primary to new primary
                await LibraryManager.RerouteLinkedChildReferencesAsync(oldPrimary.Id, newPrimary.Id).ConfigureAwait(false);
            }
        }

        private static async Task ReattachRemovedUserDataAsync(List<BaseItem> actuallyRemoved, List<BaseItem> validChildren, CancellationToken cancellationToken)
        {
            if (actuallyRemoved.Count > 0)
            {
                var removedKeys = actuallyRemoved.SelectMany(i => i.GetUserDataKeys()).ToHashSet();
                foreach (var child in validChildren)
                {
                    if (child.GetUserDataKeys().Any(removedKeys.Contains))
                    {
                        await child.ReattachUserDataAsync(cancellationToken).ConfigureAwait(false);
                    }
                }
            }
        }

        private async Task PromoteToPrimaryVersionAsync(Video newPrimary, CancellationToken cancellationToken)
        {
            if (!newPrimary.PrimaryVersionId.HasValue && newPrimary.OwnerId.IsEmpty())
            {
                return;
            }

            Logger.LogInformation(
                "Promoting {Name} ({Id}) to the primary version of its group",
                newPrimary.Name,
                newPrimary.Id);

            newPrimary.SetPrimaryVersionId(null);
            newPrimary.OwnerId = Guid.Empty;
            await newPrimary.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, cancellationToken).ConfigureAwait(false);
        }

        private async Task RefreshMetadataRecursive(IList<BaseItem> children, MetadataRefreshOptions refreshOptions, bool recursive, IProgress<double> progress, CancellationToken cancellationToken)
        {
            await RunTasks(
                (baseItem, innerProgress) => RefreshChildMetadata(baseItem, refreshOptions, recursive && baseItem.IsFolder, innerProgress, cancellationToken),
                children,
                progress,
                cancellationToken).ConfigureAwait(false);
        }

        private async Task RefreshAllMetadataForContainer(IMetadataContainer container, MetadataRefreshOptions refreshOptions, IProgress<double> progress, CancellationToken cancellationToken)
        {
            if (container is Series series)
            {
                await series.RefreshMetadata(refreshOptions, cancellationToken).ConfigureAwait(false);
            }

            await container.RefreshAllMetadata(refreshOptions, progress, cancellationToken).ConfigureAwait(false);
        }

        private async Task RefreshChildMetadata(BaseItem child, MetadataRefreshOptions refreshOptions, bool recursive, IProgress<double> progress, CancellationToken cancellationToken)
        {
            if (child is IMetadataContainer container)
            {
                await RefreshAllMetadataForContainer(container, refreshOptions, progress, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                if (refreshOptions.RefreshItem(child))
                {
                    await child.RefreshMetadata(refreshOptions, cancellationToken).ConfigureAwait(false);
                }

                if (recursive && child is Folder folder)
                {
                    folder.Children = null; // invalidate cached children.
                    try
                    {
                        await folder.RefreshMetadataRecursive(folder.Children.Except([this, child]).ToList(), refreshOptions, true, progress, cancellationToken).ConfigureAwait(false);
                    }
                    finally
                    {
                        folder.ReleaseCachedChildren();
                    }
                }
            }
        }

        /// <summary>
        /// Refreshes the children.
        /// </summary>
        /// <param name="children">The children.</param>
        /// <param name="directoryService">The directory service.</param>
        /// <param name="progress">The progress.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>Task.</returns>
        private async Task ValidateSubFolders(IList<Folder> children, IDirectoryService directoryService, IProgress<double> progress, CancellationToken cancellationToken)
        {
            await RunTasks(
                (folder, innerProgress) => folder.ValidateChildrenInternal(innerProgress, true, false, false, null, directoryService, cancellationToken),
                children,
                progress,
                cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Runs an action block on a list of children.
        /// </summary>
        /// <param name="task">The task to run for each child.</param>
        /// <param name="children">The list of children.</param>
        /// <param name="progress">The progress.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>Task.</returns>
        private async Task RunTasks<T>(Func<T, IProgress<double>, Task> task, IList<T> children, IProgress<double> progress, CancellationToken cancellationToken)
        {
            await LimitedConcurrencyLibraryScheduler
                .Enqueue(
                    children.ToArray(),
                    task,
                    progress,
                    cancellationToken)
                .ConfigureAwait(false);
        }

        /// <summary>
        /// Get the children of this folder from the actual file system.
        /// </summary>
        /// <returns>IEnumerable{BaseItem}.</returns>
        /// <param name="directoryService">The directory service to use for operation.</param>
        /// <returns>Returns set of base items.</returns>
        protected virtual IEnumerable<BaseItem> GetNonCachedChildren(IDirectoryService directoryService)
        {
            var collectionType = LibraryManager.GetContentType(this);
            var libraryOptions = LibraryManager.GetLibraryOptions(this);

            return LibraryManager.ResolvePaths(GetFileSystemChildren(directoryService), directoryService, this, libraryOptions, collectionType);
        }

        private IReadOnlyList<BaseItem> GetChildrenForValidation()
        {
            return ItemRepository.GetItemList(new InternalItemsQuery
            {
                Parent = this,
                GroupByPresentationUniqueKey = false,
                IncludeAlternateVersions = true,
                DtoOptions = new DtoOptions(true)
            });
        }

        private readonly record struct ChildMetadataRefreshContext(bool RefreshChildMetadata, IProgress<double> Progress, bool Recursive, MetadataRefreshOptions RefreshOptions, bool ValidChildrenNeedGeneration, List<BaseItem> AccessibleChildren);

        private readonly record struct FileSystemChildrenContext(IProgress<double> Progress, bool Recursive, IDirectoryService DirectoryService, bool AllowRemoveRoot, List<BaseItem> ValidChildren, List<BaseItem> AccessibleChildren);

        private readonly record struct ResolvedChildrenContext(IDirectoryService DirectoryService, bool AllowRemoveRoot, Dictionary<Guid, BaseItem> CurrentChildren, Dictionary<string, BaseItem> CurrentChildrenByPath, List<BaseItem> ValidChildren, List<BaseItem> AccessibleChildren, List<BaseItem> NewItems, List<BaseItem> ActuallyRemoved);

        private readonly record struct RemovedChildrenContext(HashSet<string> AlternateVersionPaths, List<BaseItem> ValidChildren, List<(Video OldPrimary, Video NewPrimary)> ReplacedPrimaries, List<BaseItem> ActuallyRemoved);

        /// <summary>
        /// Contains constants used when reporting scan progress.
        /// </summary>
        private static class ProgressHelpers
        {
            /// <summary>
            /// Reported after the folders immediate children are retrieved.
            /// </summary>
            public const int RetrievedChildren = 5;

            /// <summary>
            /// Reported after add, updating, or deleting child items from the LibraryManager.
            /// </summary>
            public const int UpdatedChildItems = 10;

            /// <summary>
            /// Reported once subfolders are scanned.
            /// When scanning subfolders, the progress will be between [UpdatedItems, ScannedSubfolders].
            /// </summary>
            public const int ScannedSubfolders = 50;

            /// <summary>
            /// Reported once metadata is refreshed.
            /// When refreshing metadata, the progress will be between [ScannedSubfolders, MetadataRefreshed].
            /// </summary>
            public const int RefreshedMetadata = 100;

            /// <summary>
            /// Gets the current progress given the previous step, next step, and progress in between.
            /// </summary>
            /// <param name="previousProgressStep">The previous progress step.</param>
            /// <param name="nextProgressStep">The next progress step.</param>
            /// <param name="currentProgress">The current progress step.</param>
            /// <returns>The progress.</returns>
            public static double GetProgress(int previousProgressStep, int nextProgressStep, double currentProgress)
            {
                return previousProgressStep + ((nextProgressStep - previousProgressStep) * (currentProgress / 100));
            }
        }
    }
}
