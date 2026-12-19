using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using AsyncKeyedLock;
using J2N.Collections.Generic.Extensions;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Extensions;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Drawing;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.IO;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Trickplay;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Server.Implementations.Trickplay;

public partial class TrickplayManager
{
    private List<int> FindOrphanedTrickplayWidths(Video video, Dictionary<int, TrickplayInfo> existing, CancellationToken cancellationToken)
    {
        var orphanedWidths = new List<int>();
        foreach (var (width, info) in existing)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var localDir = GetTrickplayDirectory(video, info.TileWidth, info.TileHeight, info.Width, false);
            var mediaDir = GetTrickplayDirectory(video, info.TileWidth, info.TileHeight, info.Width, true);
            if (!HasTrickplayTiles(localDir) && !HasTrickplayTiles(mediaDir))
            {
                orphanedWidths.Add(width);
            }
        }

        return orphanedWidths;
    }

    private async Task RemoveOrphanedTrickplayAsync(Video video, Dictionary<int, TrickplayInfo> existing, List<int> orphanedWidths, CancellationToken cancellationToken)
    {
        if (orphanedWidths.Count > 0)
        {
            var dbContext = await _dbProvider.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            await using (dbContext.ConfigureAwait(false))
            {
                await dbContext.TrickplayInfos
                    .Where(i => i.ItemId.Equals(video.Id) && orphanedWidths.Contains(i.Width))
                    .ExecuteDeleteAsync(cancellationToken)
                    .ConfigureAwait(false);
            }

            foreach (var width in orphanedWidths)
            {
                _logger.LogInformation("Removed orphaned trickplay DB entry width={Width} for {Path}", width, video.Path);
                existing.Remove(width);
            }
        }
    }
}
