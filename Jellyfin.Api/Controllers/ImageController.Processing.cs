using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.ComponentModel.DataAnnotations;
using System.Diagnostics.CodeAnalysis;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Mime;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Api.Attributes;
using Jellyfin.Api.Extensions;
using Jellyfin.Api.Helpers;
using Jellyfin.Extensions;
using MediaBrowser.Common.Api;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Drawing;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Branding;
using MediaBrowser.Model.Drawing;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Net;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Headers;

namespace Jellyfin.Api.Controllers;

/// <summary>
/// Image controller.
/// </summary>
public partial class ImageController
{
    private ImageInfo? GetImageInfo(BaseItem item, ItemImageInfo info, int? imageIndex)
    {
        int? width = null;
        int? height = null;
        string? blurhash = null;
        long length = 0;

        try
        {
            if (info.IsLocalFile)
            {
                var fileInfo = _fileSystem.GetFileInfo(info.Path);
                length = fileInfo.Length;

                blurhash = info.BlurHash;
                width = info.Width;
                height = info.Height;

                if (width <= 0 || height <= 0)
                {
                    width = null;
                    height = null;
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting image information for {Item}", item.Name);
        }

        try
        {
            return new ImageInfo
            {
                Path = info.Path,
                ImageIndex = imageIndex,
                ImageType = info.Type,
                ImageTag = _imageProcessor.GetImageCacheTag(item, info),
                Size = length,
                BlurHash = blurhash,
                Width = width,
                Height = height
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting image information for {Path}", info.Path);
            return null;
        }
    }

    private async Task<ActionResult> GetImageInternal(
        Guid itemId,
        ImageType imageType,
        int? imageIndex,
        string? tag,
        ImageFormat? format,
        int? maxWidth,
        int? maxHeight,
        double? percentPlayed,
        int? unplayedCount,
        int? width,
        int? height,
        int? quality,
        int? fillWidth,
        int? fillHeight,
        int? blur,
        string? backgroundColor,
        string? foregroundLayer,
        BaseItem? item,
        ItemImageInfo? imageInfo = null)
    {
        percentPlayed = NormalizePercentPlayed(percentPlayed);

        unplayedCount = NormalizeUnplayedCount(unplayedCount, percentPlayed);

        if (imageInfo is null)
        {
            imageInfo = item?.GetImageInfo(imageType, imageIndex ?? 0);
            if (imageInfo is null)
            {
                return NotFound(string.Format(NumberFormatInfo.InvariantInfo, "{0} does not have an image of type {1}", item?.Name, imageType));
            }
        }

        var outputFormats = GetOutputFormats(format);

        var cacheDuration = GetCacheDuration(tag);

        var responseHeaders = new Dictionary<string, string>
        {
            { "transferMode.dlna.org", "Interactive" },
            { "realTimeInfo.dlna.org", "DLNA.ORG_TLAG=*" }
        };

        imageInfo = await ConvertImageToLocalIfRemote(item, imageInfo, imageIndex).ConfigureAwait(false);

        var options = new ImageProcessingOptions
        {
            Height = height,
            ImageIndex = imageIndex ?? 0,
            Image = imageInfo,
            Item = item,
            ItemId = itemId,
            MaxHeight = maxHeight,
            MaxWidth = maxWidth,
            FillHeight = fillHeight,
            FillWidth = fillWidth,
            Quality = quality ?? 100,
            Width = width,
            PercentPlayed = percentPlayed ?? 0,
            UnplayedCount = unplayedCount,
            Blur = blur,
            BackgroundColor = backgroundColor,
            ForegroundLayer = foregroundLayer,
            SupportedOutputFormats = outputFormats
        };

        return await GetImageResult(
            options,
            cacheDuration,
            responseHeaders,
            tag).ConfigureAwait(false);
    }

    private static double? NormalizePercentPlayed(double? percentPlayed)
    {
        if (percentPlayed.HasValue)
        {
            if (percentPlayed.Value <= 0)
            {
                percentPlayed = null;
            }
            else if (percentPlayed.Value >= 100)
            {
                percentPlayed = null;
            }
        }

        return percentPlayed;
    }

    private static int? NormalizeUnplayedCount(int? unplayedCount, double? percentPlayed)
    {
        if (percentPlayed.HasValue)
        {
            unplayedCount = null;
        }

        if (unplayedCount.HasValue
            && unplayedCount.Value <= 0)
        {
            unplayedCount = null;
        }

        return unplayedCount;
    }

    private static TimeSpan? GetCacheDuration(string? tag)
    {
        TimeSpan? cacheDuration = null;

        if (!string.IsNullOrEmpty(tag))
        {
            cacheDuration = TimeSpan.FromDays(365);
        }

        return cacheDuration;
    }

    private async Task<ItemImageInfo> ConvertImageToLocalIfRemote(BaseItem? item, ItemImageInfo imageInfo, int? imageIndex)
    {
        if (!imageInfo.IsLocalFile && item is not null)
        {
            imageInfo = await _libraryManager.ConvertImageToLocal(item, imageInfo, imageIndex ?? 0).ConfigureAwait(false);
        }

        return imageInfo;
    }

    private ImageFormat[] GetOutputFormats(ImageFormat? format)
    {
        if (format.HasValue)
        {
            return [format.Value];
        }

        return GetClientSupportedFormats();
    }

    private ImageFormat[] GetClientSupportedFormats()
    {
        var supportedFormats = Request.Headers.GetCommaSeparatedValues(HeaderNames.Accept);
        StripFormatParameters(supportedFormats);

        var acceptParam = Request.Query[HeaderNames.Accept];

        var supportsWebP = SupportsFormat(supportedFormats, acceptParam, ImageFormat.Webp, false);

        if (!supportsWebP)
        {
            var userAgent = Request.Headers[HeaderNames.UserAgent].ToString();
            if (userAgent.Contains("crosswalk", StringComparison.OrdinalIgnoreCase)
                && userAgent.Contains("android", StringComparison.OrdinalIgnoreCase))
            {
                supportsWebP = true;
            }
        }

        var formats = new List<ImageFormat>(4);

        if (supportsWebP)
        {
            formats.Add(ImageFormat.Webp);
        }

        formats.Add(ImageFormat.Jpg);
        formats.Add(ImageFormat.Png);

        if (SupportsFormat(supportedFormats, acceptParam, ImageFormat.Gif, true))
        {
            formats.Add(ImageFormat.Gif);
        }

        return formats.ToArray();
    }

    private static void StripFormatParameters(string[] supportedFormats)
    {
        for (var i = 0; i < supportedFormats.Length; i++)
        {
            // Remove charsets etc. (anything after semi-colon)
            var type = supportedFormats[i];
            int index = type.IndexOf(';', StringComparison.Ordinal);
            if (index != -1)
            {
                supportedFormats[i] = type.Substring(0, index);
            }
        }
    }

    private bool SupportsFormat(IReadOnlyCollection<string> requestAcceptTypes, string? acceptParam, ImageFormat format, bool acceptAll)
    {
        if (requestAcceptTypes.Contains(format.GetMimeType()))
        {
            return true;
        }

        if (acceptAll && requestAcceptTypes.Contains("*/*"))
        {
            return true;
        }

        // Review if this should be jpeg, jpg or both for ImageFormat.Jpg
        var normalized = format.ToString().ToLowerInvariant();
        return string.Equals(acceptParam, normalized, StringComparison.OrdinalIgnoreCase);
    }

    private async Task<ActionResult> GetImageResult(
        ImageProcessingOptions imageProcessingOptions,
        TimeSpan? cacheDuration,
        IDictionary<string, string> headers,
        string? tag)
    {
        var (imagePath, imageContentType, dateImageModified) = await _imageProcessor.ProcessImage(imageProcessingOptions).ConfigureAwait(false);

        var disableCaching = Request.Headers[HeaderNames.CacheControl].Contains("no-cache");
        var hasTag = !string.IsNullOrEmpty(tag);

        foreach (var (key, value) in headers)
        {
            Response.Headers.Append(key, value);
        }

        Response.ContentType = imageContentType ?? MediaTypeNames.Text.Plain;
        Response.Headers.Append(HeaderNames.Age, Convert.ToInt64((DateTime.UtcNow - dateImageModified).TotalSeconds).ToString(CultureInfo.InvariantCulture));
        Response.Headers.Append(HeaderNames.Vary, HeaderNames.Accept);

        Response.Headers.ContentDisposition = "attachment";

        if (disableCaching)
        {
            Response.Headers.Append(HeaderNames.CacheControl, "no-cache, no-store, must-revalidate");
            Response.Headers.Append(HeaderNames.Pragma, "no-cache, no-store, must-revalidate");
        }
        else
        {
            AppendPublicCacheControl(cacheDuration);

            Response.Headers.Append(HeaderNames.LastModified, dateImageModified.ToUniversalTime().ToString("ddd, dd MMM yyyy HH:mm:ss \"GMT\"", CultureInfo.InvariantCulture));

            // Add ETag header for stronger cache validation when tag is provided
            if (hasTag)
            {
                Response.Headers.Append(HeaderNames.ETag, $"\"{tag}\"");

                // Check If-None-Match header for ETag-based validation (preferred over If-Modified-Since)
                var ifNoneMatch = Request.Headers[HeaderNames.IfNoneMatch].ToString();
                if (IsEntityTagMatch(ifNoneMatch, tag))
                {
                    Response.StatusCode = StatusCodes.Status304NotModified;
                    return new ContentResult();
                }
            }

            // Check If-Modified-Since header for time-based validation
            if (DateTime.TryParse(Request.Headers[HeaderNames.IfModifiedSince], CultureInfo.InvariantCulture, out var ifModifiedSinceHeader))
            {
                // Return 304 if the image has not been modified since the client's cached version
                if (dateImageModified <= ifModifiedSinceHeader)
                {
                    Response.StatusCode = StatusCodes.Status304NotModified;
                    return new ContentResult();
                }
            }
        }

        return PhysicalFile(imagePath, imageContentType ?? MediaTypeNames.Text.Plain);
    }

    private void AppendPublicCacheControl(TimeSpan? cacheDuration)
    {
        if (cacheDuration.HasValue)
        {
            // When tag is provided, the URL is effectively immutable - the tag changes when the image changes
            Response.Headers.Append(HeaderNames.CacheControl, "public, max-age=" + cacheDuration.Value.TotalSeconds + ", immutable");
        }
        else
        {
            Response.Headers.Append(HeaderNames.CacheControl, "public");
        }
    }

    private static bool IsEntityTagMatch(string ifNoneMatch, string? tag)
    {
        return !string.IsNullOrEmpty(ifNoneMatch)
            && (string.Equals(ifNoneMatch, $"\"{tag}\"", StringComparison.Ordinal)
                || string.Equals(ifNoneMatch, tag, StringComparison.Ordinal));
    }

    internal static bool TryGetImageExtensionFromContentType(string? contentType, [NotNullWhen(true)] out string? extension)
    {
        extension = null;
        if (string.IsNullOrEmpty(contentType))
        {
            return false;
        }

        if (MediaTypeHeaderValue.TryParse(contentType, out var parsedValue)
            && parsedValue.MediaType.HasValue
            && MimeTypes.IsImage(parsedValue.MediaType.Value))
        {
            extension = MimeTypes.ToExtension(parsedValue.MediaType.Value);
            return extension is not null;
        }

        return false;
    }
}
