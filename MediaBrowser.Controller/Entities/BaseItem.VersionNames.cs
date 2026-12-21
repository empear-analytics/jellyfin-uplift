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
        private void AddFileNameVersionTerms(List<string> terms, string path, string commonPrefix)
        {
            var displayName = System.IO.Path.GetFileNameWithoutExtension(path);

            // Prefer the suffix that differs from the other versions: strip the prefix shared by
            // all sibling files. This works regardless of folder layout, so it also labels episode
            // versions that share a season folder (e.g. "Greyscale" instead of the full
            // "Show - S01E02 - Title - Greyscale"). The prefix is already retreated to a delimiter
            // boundary (see GetCommonVersionPrefix).
            if (IsLabelledByCommonPrefix(displayName, commonPrefix))
            {
                AddVersionLabelTerm(terms, displayName, commonPrefix);
            }

            // Fall back to the containing folder name (the common layout for movie versions, and
            // the path taken when no common prefix could be derived).
            if (terms.Count == 0 && HasLocalAlternateVersions)
            {
                var containingFolderName = System.IO.Path.GetFileName(ContainingFolderPath);
                if (displayName.Length > containingFolderName.Length && displayName.StartsWith(containingFolderName, StringComparison.OrdinalIgnoreCase))
                {
                    AddVersionLabelTerm(terms, displayName, containingFolderName);
                }
            }

            if (terms.Count == 0)
            {
                terms.Add(displayName);
            }
        }

        private static bool IsLabelledByCommonPrefix(string displayName, string commonPrefix)
        {
            return !string.IsNullOrEmpty(commonPrefix)
                && displayName.Length > commonPrefix.Length
                && displayName.StartsWith(commonPrefix, StringComparison.OrdinalIgnoreCase);
        }

        private static void AddVersionLabelTerm(List<string> terms, string displayName, string prefix)
        {
            var name = displayName.AsSpan(prefix.Length).TrimStart([' ', .. VersionDelimiters]);
            if (!name.IsWhiteSpace())
            {
                terms.Add(name.ToString());
            }
        }

        private static void AddVideoFormatTerms(List<string> terms, Video video)
        {
            if (video.Video3DFormat.HasValue)
            {
                terms.Add("3D");
            }

            if (video.VideoType == VideoType.BluRay)
            {
                terms.Add("Bluray");
            }
            else if (video.VideoType == VideoType.Dvd)
            {
                terms.Add("DVD");
            }
            else if (video.VideoType == VideoType.Iso)
            {
                if (video.IsoType.HasValue)
                {
                    if (video.IsoType.Value == IsoType.BluRay)
                    {
                        terms.Add("Bluray");
                    }
                    else if (video.IsoType.Value == IsoType.Dvd)
                    {
                        terms.Add("DVD");
                    }
                }
                else
                {
                    terms.Add("ISO");
                }
            }
        }
    }
}
