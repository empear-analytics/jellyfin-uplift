#nullable disable

#pragma warning disable CS1591

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Extensions;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.LiveTv;
using Microsoft.Extensions.Logging;

namespace Jellyfin.LiveTv.TunerHosts
{
    /// <content>
    /// Part of the class: the moved members.
    /// </content>
    public partial class M3uParser
    {
        private string GetChannelNumber(string extInf, Dictionary<string, string> attributes, string mediaUrl)
        {
            var nameParts = extInf.Split(',', StringSplitOptions.RemoveEmptyEntries);
            var nameInExtInf = nameParts.Length > 1 ? nameParts[^1].AsSpan().Trim() : ReadOnlySpan<char>.Empty;

            string numberString = null;

            if (attributes.TryGetValue("tvg-chno", out var attributeValue)
                && double.TryParse(attributeValue, CultureInfo.InvariantCulture, out _))
            {
                numberString = attributeValue;
            }

            numberString = GetFallbackChannelNumber(attributes, nameInExtInf, numberString);

            if (!IsValidChannelNumber(numberString))
            {
                numberString = null;
            }

            if (!string.IsNullOrWhiteSpace(numberString))
            {
                numberString = numberString.Trim();
            }
            else
            {
                numberString = GetChannelNumberFromUrl(mediaUrl);
            }

            return numberString;
        }

        private static string GetFallbackChannelNumber(Dictionary<string, string> attributes, ReadOnlySpan<char> nameInExtInf, string numberString)
        {
            if (!IsValidChannelNumber(numberString))
            {
                numberString = GetNumericIdChannelNumber(attributes, numberString);

                numberString = GetSatIpChannelNumber(nameInExtInf, numberString);
            }

            return numberString;
        }

        private static string GetNumericIdChannelNumber(Dictionary<string, string> attributes, string numberString)
        {
            if (attributes.TryGetValue("tvg-id", out var attributeValue))
            {
                if (double.TryParse(attributeValue, CultureInfo.InvariantCulture, out _))
                {
                    numberString = attributeValue;
                }
                else if (attributes.TryGetValue("channel-id", out attributeValue)
                    && double.TryParse(attributeValue, CultureInfo.InvariantCulture, out _))
                {
                    numberString = attributeValue;
                }
            }

            return numberString;
        }

        private static string GetSatIpChannelNumber(ReadOnlySpan<char> nameInExtInf, string numberString)
        {
            if (!string.IsNullOrWhiteSpace(numberString))
            {
                return numberString;
            }

            // Using this as a fallback now as this leads to Problems with channels like "5 USA"
            // where 5 isn't meant to be the channel number
            // Check for channel number with the format from SatIp
            // #EXTINF:0,84. VOX Schweiz
            // #EXTINF:0,84.0 - VOX Schweiz
            if (nameInExtInf.IsEmpty || nameInExtInf.IsWhiteSpace())
            {
                return numberString;
            }

            var numberIndex = nameInExtInf.IndexOf(' ');
            if (numberIndex <= 0)
            {
                return numberString;
            }

            var numberPart = nameInExtInf[..numberIndex].Trim(stackalloc[] { ' ', '.' });
            if (double.TryParse(numberPart, CultureInfo.InvariantCulture, out _))
            {
                numberString = numberPart.ToString();
            }

            return numberString;
        }

        private static string GetChannelNumberFromUrl(string mediaUrl)
        {
            string numberString;

            if (string.IsNullOrWhiteSpace(mediaUrl))
            {
                numberString = null;
            }
            else
            {
                try
                {
                    numberString = Path.GetFileNameWithoutExtension(mediaUrl.AsSpan().RightPart('/')).ToString();

                    if (!IsValidChannelNumber(numberString))
                    {
                        numberString = null;
                    }
                }
                catch
                {
                    // Seeing occasional argument exception here
                    numberString = null;
                }
            }

            return numberString;
        }

        private static bool IsValidChannelNumber(string numberString)
        {
            if (IsPlaceholderChannelNumber(numberString))
            {
                return false;
            }

            return double.TryParse(numberString, CultureInfo.InvariantCulture, out _);
        }

        private static bool IsPlaceholderChannelNumber(string numberString)
        {
            return string.IsNullOrWhiteSpace(numberString)
                || string.Equals(numberString, "-1", StringComparison.Ordinal)
                || string.Equals(numberString, "0", StringComparison.Ordinal);
        }
    }
}
