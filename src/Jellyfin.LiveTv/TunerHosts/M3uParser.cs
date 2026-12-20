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
    public partial class M3uParser
    {
        private const string ExtInfPrefix = "#EXTINF:";

        private readonly ILogger _logger;
        private readonly IHttpClientFactory _httpClientFactory;

        public M3uParser(ILogger logger, IHttpClientFactory httpClientFactory)
        {
            _logger = logger;
            _httpClientFactory = httpClientFactory;
        }

        [GeneratedRegex(@"([a-z0-9\-_]+)=\""([^""]+)\""", RegexOptions.IgnoreCase, "en-US")]
        private static partial Regex KeyValueRegex();

        public async Task<List<ChannelInfo>> Parse(TunerHostInfo info, string channelIdPrefix, CancellationToken cancellationToken)
        {
            // Read the file and display it line by line.
            using (var reader = new StreamReader(await GetListingsStream(info, cancellationToken).ConfigureAwait(false)))
            {
                return await GetChannelsAsync(reader, channelIdPrefix, info.Id).ConfigureAwait(false);
            }
        }

        public async Task<Stream> GetListingsStream(TunerHostInfo info, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(info);

            if (!info.Url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                return AsyncFile.OpenRead(info.Url);
            }

            using var requestMessage = new HttpRequestMessage(HttpMethod.Get, info.Url);
            if (!string.IsNullOrEmpty(info.UserAgent))
            {
                requestMessage.Headers.UserAgent.TryParseAdd(info.UserAgent);
            }

            // Set HttpCompletionOption.ResponseHeadersRead to prevent timeouts on larger files
            var response = await _httpClientFactory.CreateClient(NamedClient.Default)
                .SendAsync(requestMessage, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            return await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        }

        private async Task<List<ChannelInfo>> GetChannelsAsync(TextReader reader, string channelIdPrefix, string tunerHostId)
        {
            var channels = new List<ChannelInfo>();
            string extInf = string.Empty;

            var listing = new ChannelListing(channelIdPrefix, tunerHostId);

            await foreach (var line in reader.ReadAllLinesAsync().ConfigureAwait(false))
            {
                extInf = ReadChannelLine(line, extInf, channels, listing);
            }

            return channels;
        }

        private string ReadChannelLine(string line, string extInf, List<ChannelInfo> channels, ChannelListing listing)
        {
            var trimmedLine = line.Trim();
            if (string.IsNullOrWhiteSpace(trimmedLine))
            {
                return extInf;
            }

            if (trimmedLine.StartsWith("#EXTM3U", StringComparison.OrdinalIgnoreCase))
            {
                return extInf;
            }

            if (trimmedLine.StartsWith(ExtInfPrefix, StringComparison.OrdinalIgnoreCase))
            {
                extInf = trimmedLine.Substring(ExtInfPrefix.Length).Trim();
            }
            else if (!string.IsNullOrWhiteSpace(extInf) && !trimmedLine.StartsWith('#'))
            {
                if (!IsValidChannelUrl(trimmedLine))
                {
                    _logger.LogWarning("Skipping M3U channel entry with non-HTTP path: {Path}", trimmedLine);
                    extInf = string.Empty;
                    return extInf;
                }

                var channel = GetChannelInfo(extInf, listing.TunerHostId, trimmedLine);
                channel.Id = listing.ChannelIdPrefix + trimmedLine.GetMD5().ToString("N", CultureInfo.InvariantCulture);

                channel.Path = trimmedLine;
                channels.Add(channel);
                _logger.LogInformation("Parsed channel: {ChannelName}", channel.Name);
                extInf = string.Empty;
            }

            return extInf;
        }

        private ChannelInfo GetChannelInfo(string extInf, string tunerHostId, string mediaUrl)
        {
            var channel = new ChannelInfo()
            {
                TunerHostId = tunerHostId
            };

            extInf = extInf.Trim();

            var attributes = ParseExtInf(extInf, out string remaining);
            extInf = remaining;

            if (attributes.TryGetValue("tvg-logo", out string tvgLogo))
            {
                channel.ImageUrl = tvgLogo;
            }
            else if (attributes.TryGetValue("logo", out string logo))
            {
                channel.ImageUrl = logo;
            }

            if (attributes.TryGetValue("group-title", out string groupTitle))
            {
                channel.ChannelGroup = groupTitle;
            }

            channel.Name = GetChannelName(extInf, attributes);
            channel.Number = GetChannelNumber(extInf, attributes, mediaUrl);

            attributes.TryGetValue("tvg-id", out string tvgId);

            attributes.TryGetValue("channel-id", out string channelId);

            channel.TunerChannelId = string.IsNullOrWhiteSpace(tvgId) ? channelId : tvgId;

            var channelIdValues = new List<string>();
            if (!string.IsNullOrWhiteSpace(channelId))
            {
                channelIdValues.Add(channelId);
            }

            if (!string.IsNullOrWhiteSpace(tvgId))
            {
                channelIdValues.Add(tvgId);
            }

            if (channelIdValues.Count > 0)
            {
                channel.Id = string.Join('_', channelIdValues);
            }

            return channel;
        }

        private static bool IsValidChannelUrl(string url)
        {
            return Uri.TryCreate(url, UriKind.Absolute, out var uri)
                && (string.Equals(uri.Scheme, "http", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(uri.Scheme, "rtsp", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(uri.Scheme, "rtp", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(uri.Scheme, "udp", StringComparison.OrdinalIgnoreCase));
        }

        private readonly record struct ChannelListing(string ChannelIdPrefix, string TunerHostId);
    }
}
