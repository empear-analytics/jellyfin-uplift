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
    private async Task<ActionResult> GetImageResult(
        ImageProcessingOptions imageProcessingOptions,
        TimeSpan? cacheDuration,
        IDictionary<string, string> headers,
        string? tag)
    {
        var (imagePath, imageContentType, dateImageModified) = await _imageProcessor.ProcessImage(imageProcessingOptions).ConfigureAwait(false);

        var disableCaching = Request.Headers[HeaderNames.CacheControl].Contains("no-cache");
        var hasTag = !string.IsNullOrEmpty(tag);

        AppendImageResponseHeaders(headers, imageContentType, dateImageModified);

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

    private void AppendImageResponseHeaders(IDictionary<string, string> headers, string? imageContentType, DateTime dateImageModified)
    {
        foreach (var (key, value) in headers)
        {
            Response.Headers.Append(key, value);
        }

        Response.ContentType = imageContentType ?? MediaTypeNames.Text.Plain;
        Response.Headers.Append(HeaderNames.Age, Convert.ToInt64((DateTime.UtcNow - dateImageModified).TotalSeconds).ToString(CultureInfo.InvariantCulture));
        Response.Headers.Append(HeaderNames.Vary, HeaderNames.Accept);

        Response.Headers.ContentDisposition = "attachment";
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
