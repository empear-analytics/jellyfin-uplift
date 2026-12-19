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
    private void MoveMediaTrickplayToLocal(Video video, DirectoryInfo localOutputDir, DirectoryInfo mediaOutputDir)
    {
        var mediaDirFiles = mediaOutputDir.EnumerateFiles();
        var localDirExists = localOutputDir.Exists;
        if (CanMoveMediaFilesToLocal(mediaDirFiles, localDirExists, localOutputDir))
        {
            // Move images from media dir to local dir
            MoveContent(mediaOutputDir.FullName, localOutputDir.FullName);
            _logger.LogInformation("Moved trickplay images for {ItemName} to {Location}", video.Name, localOutputDir);
        }
    }

    private void MoveLocalTrickplayToMedia(Video video, DirectoryInfo localOutputDir, DirectoryInfo mediaOutputDir)
    {
        var localDirFiles = localOutputDir.EnumerateFiles();
        var mediaDirExists = mediaOutputDir.Exists;
        if (CanMoveLocalFilesToMedia(localDirFiles, mediaDirExists, mediaOutputDir))
        {
            // Move images from local dir to media dir
            MoveContent(localOutputDir.FullName, mediaOutputDir.FullName);
            _logger.LogInformation("Moved trickplay images for {ItemName} to {Location}", video.Name, mediaOutputDir);
        }
    }

    private static bool CanMoveMediaFilesToLocal(IEnumerable<FileInfo> mediaDirFiles, bool localDirExists, DirectoryInfo localOutputDir)
    {
        return mediaDirFiles.Any() && ((localDirExists && localOutputDir.EnumerateFiles().Any()) || !localDirExists);
    }

    private static bool CanMoveLocalFilesToMedia(IEnumerable<FileInfo> localDirFiles, bool mediaDirExists, DirectoryInfo mediaOutputDir)
    {
        return localDirFiles.Any() && ((mediaDirExists && mediaOutputDir.EnumerateFiles().Any()) || !mediaDirExists);
    }
}
