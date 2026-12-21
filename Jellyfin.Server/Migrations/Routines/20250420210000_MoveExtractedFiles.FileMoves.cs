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
    private bool MoveSubtitleAndAttachmentFiles(Guid id, string? path, ICollection<MediaStreamInfo>? mediaStreams, JellyfinDbContext context)
    {
        var itemIdString = id.ToString("N", CultureInfo.InvariantCulture);
        var modified = false;
        var owner = new ExtractedFileOwner(id, itemIdString, path);
        if (mediaStreams is not null)
        {
            foreach (var mediaStream in mediaStreams)
            {
                modified = MoveSubtitleFile(owner, mediaStream, modified);
            }
        }

#pragma warning disable CA1309 // Use ordinal string comparison
        var attachments = context.AttachmentStreamInfos.Where(a => a.ItemId.Equals(id) && !string.Equals(a.Codec, "mjpeg")).ToList();
#pragma warning restore CA1309 // Use ordinal string comparison
        var shouldExtractOneByOne = attachments.Any(a => !string.IsNullOrEmpty(a.Filename)
                                                                              && (a.Filename.Contains('/', StringComparison.OrdinalIgnoreCase) || a.Filename.Contains('\\', StringComparison.OrdinalIgnoreCase)));
        foreach (var attachment in attachments)
        {
            modified = MoveAttachmentFile(owner, attachment, shouldExtractOneByOne, modified);
        }

        return modified;
    }

    private bool MoveSubtitleFile(ExtractedFileOwner owner, MediaStreamInfo mediaStream, bool modified)
    {
        if (mediaStream.Codec is null)
        {
            return modified;
        }

        var mediaStreamIndex = mediaStream.StreamIndex;
        var extension = GetSubtitleExtension(mediaStream.Codec);
        var oldSubtitleCachePath = GetOldSubtitleCachePath(new SubtitleSource(owner.Path, mediaStreamIndex), extension);
        if (IsMissingFile(oldSubtitleCachePath))
        {
            return modified;
        }

        var newSubtitleCachePath = _pathManager.GetSubtitlePath(owner.ItemIdString, mediaStreamIndex, extension);
        if (newSubtitleCachePath is null)
        {
            return modified;
        }

        if (File.Exists(newSubtitleCachePath))
        {
            File.Delete(oldSubtitleCachePath);
        }
        else
        {
            var newDirectory = Path.GetDirectoryName(newSubtitleCachePath);
            if (newDirectory is not null)
            {
                Directory.CreateDirectory(newDirectory);
                File.Move(oldSubtitleCachePath, newSubtitleCachePath, false);
                _logger.LogDebug("Moved subtitle {Index} for {Item} from {Source} to {Destination}", mediaStreamIndex, owner.Id, oldSubtitleCachePath, newSubtitleCachePath);

                modified = true;
            }
        }

        return modified;
    }

    private bool MoveAttachmentFile(ExtractedFileOwner owner, AttachmentStreamInfo attachment, bool shouldExtractOneByOne, bool modified)
    {
        var attachmentIndex = attachment.Index;
        var oldAttachmentPath = GetOldAttachmentDataPath(new AttachmentSource(owner.Path, attachmentIndex));
        if (IsMissingFile(oldAttachmentPath))
        {
            oldAttachmentPath = GetOldAttachmentCachePath(owner.ItemIdString, attachment, shouldExtractOneByOne);
            if (IsMissingFile(oldAttachmentPath))
            {
                return modified;
            }
        }

        var newAttachmentPath = _pathManager.GetAttachmentPath(owner.ItemIdString, attachment.Filename ?? attachmentIndex.ToString(CultureInfo.InvariantCulture));
        if (newAttachmentPath is null)
        {
            return modified;
        }

        var move = new AttachmentMove(oldAttachmentPath, newAttachmentPath, attachmentIndex);
        modified = MoveOrDeleteAttachment(owner, move, modified);

        return modified;
    }

    private bool MoveOrDeleteAttachment(ExtractedFileOwner owner, AttachmentMove move, bool modified)
    {
        if (File.Exists(move.NewAttachmentPath))
        {
            File.Delete(move.OldAttachmentPath);
        }
        else
        {
            var newDirectory = Path.GetDirectoryName(move.NewAttachmentPath);
            if (newDirectory is not null)
            {
                Directory.CreateDirectory(newDirectory);
                File.Move(move.OldAttachmentPath, move.NewAttachmentPath, false);
                _logger.LogDebug("Moved attachment {Index} for {Item} from {Source} to {Destination}", move.AttachmentIndex, owner.Id, move.OldAttachmentPath, move.NewAttachmentPath);

                modified = true;
            }
        }

        return modified;
    }

    private static bool IsMissingFile([NotNullWhen(false)] string? path)
    {
        return string.IsNullOrEmpty(path) || !File.Exists(path);
    }

    private readonly record struct AttachmentMove(string OldAttachmentPath, string NewAttachmentPath, int AttachmentIndex);
}
