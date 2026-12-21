#pragma warning disable CA5351 // Do Not Use Broken Cryptographic Algorithms

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Server.ServerSetupApp;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.IO;
using MediaBrowser.Model.IO;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Server.Migrations.Routines;

public partial class MoveExtractedFiles
{
    private string? GetOldAttachmentDataPath(AttachmentSource source)
    {
        if (source.MediaPath is null)
        {
            return null;
        }

        string filename;
        if (_fileSystem.IsPathFile(source.MediaPath))
        {
            DateTime? date;
            try
            {
                date = File.GetLastWriteTimeUtc(source.MediaPath);
            }
            catch (IOException e)
            {
                _logger.LogDebug("Skipping attachment at index {Index} for {Path}: {Exception}", source.AttachmentStreamIndex, source.MediaPath, e.Message);

                return null;
            }
            catch (UnauthorizedAccessException e)
            {
                _logger.LogDebug("Skipping subtitle at index {Index} for {Path}: {Exception}", source.AttachmentStreamIndex, source.MediaPath, e.Message);

                return null;
            }
            catch (ArgumentOutOfRangeException e)
            {
                _logger.LogDebug("Skipping attachment at index {Index} for {Path}: {Exception}", source.AttachmentStreamIndex, source.MediaPath, e.Message);

                return null;
            }

            filename = (source.MediaPath + source.AttachmentStreamIndex.ToString(CultureInfo.InvariantCulture) + "_" + date.Value.Ticks.ToString(CultureInfo.InvariantCulture)).GetMD5().ToString("D", CultureInfo.InvariantCulture);
        }
        else
        {
            filename = (source.MediaPath + source.AttachmentStreamIndex.ToString(CultureInfo.InvariantCulture)).GetMD5().ToString("D", CultureInfo.InvariantCulture);
        }

        return Path.Join(_appPaths.DataPath, "attachments", filename[..1], filename);
    }

    private string? GetOldAttachmentCachePath(string mediaSourceId, AttachmentStreamInfo attachment, bool shouldExtractOneByOne)
    {
        var attachmentFolderPath = Path.Join(_appPaths.CachePath, "attachments", mediaSourceId);
        if (shouldExtractOneByOne)
        {
            return Path.Join(attachmentFolderPath, attachment.Index.ToString(CultureInfo.InvariantCulture));
        }

        if (string.IsNullOrEmpty(attachment.Filename))
        {
            return null;
        }

        return Path.Join(attachmentFolderPath, attachment.Filename);
    }

    private string? GetOldSubtitleCachePath(SubtitleSource source, string outputSubtitleExtension)
    {
        if (source.Path is null)
        {
            return null;
        }

        DateTime? date;
        try
        {
            date = File.GetLastWriteTimeUtc(source.Path);
        }
        catch (ArgumentOutOfRangeException e)
        {
            _logger.LogDebug("Skipping subtitle at index {Index} for {Path}: {Exception}", source.StreamIndex, source.Path, e.Message);

            return null;
        }
        catch (UnauthorizedAccessException e)
        {
            _logger.LogDebug("Skipping subtitle at index {Index} for {Path}: {Exception}", source.StreamIndex, source.Path, e.Message);

            return null;
        }
        catch (IOException e)
        {
            _logger.LogDebug("Skipping subtitle at index {Index} for {Path}: {Exception}", source.StreamIndex, source.Path, e.Message);

            return null;
        }

        var ticksParam = string.Empty;
        ReadOnlySpan<char> filename = new Guid(MD5.HashData(Encoding.Unicode.GetBytes(source.Path + "_" + source.StreamIndex.ToString(CultureInfo.InvariantCulture) + "_" + date.Value.Ticks.ToString(CultureInfo.InvariantCulture) + ticksParam))) + outputSubtitleExtension;

        return Path.Join(SubtitleCachePath, filename[..1], filename);
    }

    private static string GetSubtitleExtension(string codec)
    {
        if (codec.ToLower(CultureInfo.InvariantCulture).Equals("ass", StringComparison.OrdinalIgnoreCase)
            || codec.ToLower(CultureInfo.InvariantCulture).Equals("ssa", StringComparison.OrdinalIgnoreCase))
        {
            return "." + codec;
        }
        else if (codec.Contains("pgs", StringComparison.OrdinalIgnoreCase))
        {
            return ".sup";
        }
        else
        {
            return ".srt";
        }
    }
}
