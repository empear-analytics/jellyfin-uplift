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
        private static string RetreatToVersionDelimiter(string prefix, IReadOnlyList<string> fileNames)
        {
            // Retreat to the last structural delimiter ('-', '_', '.'), skipping dots that are
            // decimal points within a number rather than delimiters (see IsDecimalPoint).
            var cut = prefix.Length;
            while (ShouldRetreatPast(prefix, cut, fileNames))
            {
                cut--;
            }

            if (cut == 0)
            {
                cut = prefix.Length;
                while (cut > 0 && prefix[cut - 1] != ' ')
                {
                    cut--;
                }
            }

            prefix = prefix[..cut];
            return prefix;
        }

        private static bool ShouldRetreatPast(string prefix, int cut, IReadOnlyList<string> fileNames)
        {
            return cut > 0
                && (Array.IndexOf(VersionDelimiters, prefix[cut - 1]) < 0
                    || IsDecimalPoint(prefix, cut - 1, fileNames));
        }

        private static bool IsNotDigitBeforeDot(string prefix, int index)
        {
            return index == 0 || prefix[index] != '.' || !char.IsDigit(prefix[index - 1]);
        }

        private static bool IsDecimalPoint(string prefix, int index, IReadOnlyList<string> fileNames)
        {
            if (IsNotDigitBeforeDot(prefix, index))
            {
                return false;
            }

            if (index + 1 < prefix.Length)
            {
                return char.IsDigit(prefix[index + 1]);
            }

            // The dot ends the prefix, so the character after it is the first one that differs between
            // the versions: only a decimal point when every version continues the number.
            for (var i = 0; i < fileNames.Count; i++)
            {
                if (fileNames[i].Length <= index + 1 || !char.IsDigit(fileNames[i][index + 1]))
                {
                    return false;
                }
            }

            return true;
        }
    }
}
