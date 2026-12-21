#nullable disable

#pragma warning disable CS1591

using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.IO;

namespace MediaBrowser.Controller.Entities
{
    public partial class Video
    {
        protected override async Task<bool> RefreshedOwnedItems(MetadataRefreshOptions options, IReadOnlyList<FileSystemMetadata> fileSystemChildren, CancellationToken cancellationToken)
        {
            var hasChanges = false;

            // The extras of a version group are maintained by its primary.
            if (!PrimaryVersionId.HasValue)
            {
                hasChanges = await base.RefreshedOwnedItems(options, fileSystemChildren, cancellationToken).ConfigureAwait(false);
            }

            // Clean up LocalAlternateVersions - remove paths that no longer exist
            hasChanges = RemoveMissingAlternateVersions(hasChanges);

            if (IsStacked)
            {
                var tasks = AdditionalParts
                    .Select(i => RefreshMetadataForOwnedVideo(options, new OwnedVideoSource(true, i), typeof(Video), cancellationToken));

                await Task.WhenAll(tasks).ConfigureAwait(false);
            }

            // Must have a parent to have additional parts or alternate versions
            // In other words, it must be part of the Parent/Child tree
            // The additional parts won't have additional parts themselves
            if (IsFileProtocol && SupportsOwnedItems)
            {
                // Check if LinkedChildren are in sync before processing
                var existingVersionCount = LibraryManager.GetLocalAlternateVersionIds(this).Count();
                var tasks = LocalAlternateVersions
                    .Select(i => RefreshMetadataForVersions(options, new OwnedVideoSource(false, i), cancellationToken));

                await Task.WhenAll(tasks).ConfigureAwait(false);

                if (existingVersionCount != LocalAlternateVersions.Length)
                {
                    hasChanges = true;
                }
            }

            return hasChanges;
        }

        private bool RemoveMissingAlternateVersions(bool hasChanges)
        {
            if (LocalAlternateVersions.Length > 0)
            {
                var validPaths = LocalAlternateVersions.Where(FileSystem.FileExists).ToArray();
                if (validPaths.Length != LocalAlternateVersions.Length)
                {
                    LocalAlternateVersions = validPaths;
                    hasChanges = true;
                }
            }

            return hasChanges;
        }
    }
}
