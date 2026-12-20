using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Api.Controllers;

public partial class VideosController
{
    private static Video ChoosePrimaryVersion(List<Video> items)
    {
        var primaryVersion = items.FirstOrDefault(i => i.MediaSourceCount > 1 && !i.PrimaryVersionId.HasValue);
        if (primaryVersion is null)
        {
            primaryVersion = items
                .OrderBy(i =>
                {
                    if (i.Video3DFormat.HasValue || i.VideoType != VideoType.VideoFile)
                    {
                        return 1;
                    }

                    return 0;
                })
                .ThenByDescending(i => i.GetDefaultVideoStream()?.Width ?? 0)
                .First();
        }

        return primaryVersion;
    }

    private static bool ContainsItemId(List<LinkedChild> children, Guid itemId)
    {
        return children.Any(i => i.ItemId.HasValue && i.ItemId.Value.Equals(itemId));
    }

    private async Task MergeIntoPrimaryAsync(Video item, Video primaryVersion, List<LinkedChild> alternateVersionsOfPrimary)
    {
        item.SetPrimaryVersionId(primaryVersion.Id);

        await item.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, CancellationToken.None).ConfigureAwait(false);

        // Re-route any playlist/collection references from this item to the primary
        await _libraryManager.RerouteLinkedChildReferencesAsync(item.Id, primaryVersion.Id).ConfigureAwait(false);

        if (!ContainsItemId(alternateVersionsOfPrimary, item.Id))
        {
            alternateVersionsOfPrimary.Add(new LinkedChild
            {
                ItemId = item.Id,
                Type = LinkedChildType.LinkedAlternateVersion
            });
        }

        foreach (var linkedItem in item.LinkedAlternateVersions)
        {
            if (linkedItem.ItemId.HasValue && !ContainsItemId(alternateVersionsOfPrimary, linkedItem.ItemId.Value))
            {
                alternateVersionsOfPrimary.Add(linkedItem);
            }
        }

        if (item.LinkedAlternateVersions.Length > 0)
        {
            item.LinkedAlternateVersions = Array.Empty<LinkedChild>();
            await item.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, CancellationToken.None).ConfigureAwait(false);
        }
    }
}
