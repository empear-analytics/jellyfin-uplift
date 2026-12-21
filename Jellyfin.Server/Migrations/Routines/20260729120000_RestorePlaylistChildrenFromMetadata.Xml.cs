using System;
using System.Collections.Generic;
using System.IO;
using System.Xml;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Server.Migrations.Routines;

internal partial class RestorePlaylistChildrenFromMetadata
{
    private List<string> ReadEntryPaths(string metadataPath, Guid playlistId)
    {
        var paths = new List<string>();
        var settings = new XmlReaderSettings
        {
            IgnoreComments = true,
            IgnoreWhitespace = true,
            IgnoreProcessingInstructions = true,
            DtdProcessing = DtdProcessing.Prohibit
        };

        try
        {
            using var reader = XmlReader.Create(metadataPath, settings);
            var inEntry = false;
            while (reader.Read())
            {
                inEntry = ReadEntryNode(reader, inEntry, paths);
            }
        }
        catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not read playlist metadata {MetadataPath} of playlist {PlaylistId}.", metadataPath, playlistId);
        }

        return paths;
    }

    private static bool ReadEntryNode(XmlReader reader, bool inEntry, List<string> paths)
    {
        if (reader.NodeType != XmlNodeType.Element)
        {
            return inEntry;
        }

        if (string.Equals(reader.Name, "PlaylistItem", StringComparison.Ordinal))
        {
            inEntry = true;
        }
        else if (inEntry && string.Equals(reader.Name, "Path", StringComparison.Ordinal))
        {
            inEntry = false;
            var value = reader.ReadElementContentAsString();
            if (!string.IsNullOrWhiteSpace(value))
            {
                paths.Add(value.Trim());
            }
        }

        return inEntry;
    }
}
