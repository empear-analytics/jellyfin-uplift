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
    private void RemoveStaleTrickplayFolders(IEnumerable<string> foldersToRemove, Video video)
    {
        foreach (var folder in foldersToRemove)
        {
            try
            {
                _logger.LogWarning("Pruning trickplay files for {Item}", video.Path);
                Directory.Delete(folder, true);
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Unable to remove trickplay directory: {Directory}: {Exception}", folder, ex);
            }
        }
    }

    private void EnsureMinimumTrickplayInterval(TrickplayOptions options)
    {
        if (options.Interval < 1000)
        {
            _logger.LogWarning("Trickplay image interval {Interval} is too small, reset to the minimum valid value of 1000", options.Interval);
            options.Interval = 1000;
        }
    }

    private void DeleteTrickplayDirectory(string trickplayDirectory)
    {
        if (Directory.Exists(trickplayDirectory))
        {
            try
            {
                Directory.Delete(trickplayDirectory, true);
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Unable to clear trickplay directory: {Directory}: {Exception}", trickplayDirectory, ex);
            }
        }
    }
}
