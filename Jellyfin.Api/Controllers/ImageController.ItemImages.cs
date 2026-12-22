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

public partial class ImageController
{
    /// <summary>
    /// Gets the item's image.
    /// </summary>
    /// <param name="itemId">Item id.</param>
    /// <param name="imageType">Image type.</param>
    /// <param name="maxWidth">The maximum image width to return.</param>
    /// <param name="maxHeight">The maximum image height to return.</param>
    /// <param name="width">The fixed image width to return.</param>
    /// <param name="height">The fixed image height to return.</param>
    /// <param name="quality">Optional. Quality setting, from 0-100. Defaults to 90 and should suffice in most cases.</param>
    /// <param name="fillWidth">Width of box to fill.</param>
    /// <param name="fillHeight">Height of box to fill.</param>
    /// <param name="tag">Optional. Supply the cache tag from the item object to receive strong caching headers.</param>
    /// <param name="format">Optional. The <see cref="ImageFormat"/> of the returned image.</param>
    /// <param name="percentPlayed">Optional. Percent to render for the percent played overlay.</param>
    /// <param name="unplayedCount">Optional. Unplayed count overlay to render.</param>
    /// <param name="blur">Optional. Blur image.</param>
    /// <param name="backgroundColor">Optional. Apply a background color for transparent images.</param>
    /// <param name="foregroundLayer">Optional. Apply a foreground layer on top of the image.</param>
    /// <param name="imageIndex">Image index.</param>
    /// <response code="200">Image stream returned.</response>
    /// <response code="404">Item not found.</response>
    /// <returns>
    /// A <see cref="FileStreamResult"/> containing the file stream on success,
    /// or a <see cref="NotFoundResult"/> if item not found.
    /// </returns>
    [HttpGet("Items/{itemId}/Images/{imageType}")]
    [HttpHead("Items/{itemId}/Images/{imageType}", Name = "HeadItemImage")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesImageFile]
    public async Task<ActionResult> GetItemImage(
        [FromRoute, Required] Guid itemId,
        [FromRoute, Required] ImageType imageType,
        [FromQuery] int? maxWidth,
        [FromQuery] int? maxHeight,
        [FromQuery] int? width,
        [FromQuery] int? height,
        [FromQuery] int? quality,
        [FromQuery] int? fillWidth,
        [FromQuery] int? fillHeight,
        [FromQuery] string? tag,
        [FromQuery] ImageFormat? format,
        [FromQuery] double? percentPlayed,
        [FromQuery] int? unplayedCount,
        [FromQuery] int? blur,
        [FromQuery] string? backgroundColor,
        [FromQuery] string? foregroundLayer,
        [FromQuery] int? imageIndex)
    {
        var item = _libraryManager.GetItemById<BaseItem>(itemId, User.GetUserId());
        if (item is null)
        {
            return NotFound();
        }

        return await GetImageInternal(
                new ImageRequest(itemId, imageType, imageIndex, tag, format),
                new ImageRenderOptions(maxWidth, maxHeight, percentPlayed, unplayedCount, width, height, quality, fillWidth, fillHeight, blur, backgroundColor, foregroundLayer),
                item)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Gets the item's image.
    /// </summary>
    /// <param name="itemId">Item id.</param>
    /// <param name="imageType">Image type.</param>
    /// <param name="imageIndex">Image index.</param>
    /// <param name="maxWidth">The maximum image width to return.</param>
    /// <param name="maxHeight">The maximum image height to return.</param>
    /// <param name="width">The fixed image width to return.</param>
    /// <param name="height">The fixed image height to return.</param>
    /// <param name="quality">Optional. Quality setting, from 0-100. Defaults to 90 and should suffice in most cases.</param>
    /// <param name="fillWidth">Width of box to fill.</param>
    /// <param name="fillHeight">Height of box to fill.</param>
    /// <param name="tag">Optional. Supply the cache tag from the item object to receive strong caching headers.</param>
    /// <param name="format">Optional. The <see cref="ImageFormat"/> of the returned image.</param>
    /// <param name="percentPlayed">Optional. Percent to render for the percent played overlay.</param>
    /// <param name="unplayedCount">Optional. Unplayed count overlay to render.</param>
    /// <param name="blur">Optional. Blur image.</param>
    /// <param name="backgroundColor">Optional. Apply a background color for transparent images.</param>
    /// <param name="foregroundLayer">Optional. Apply a foreground layer on top of the image.</param>
    /// <response code="200">Image stream returned.</response>
    /// <response code="404">Item not found.</response>
    /// <returns>
    /// A <see cref="FileStreamResult"/> containing the file stream on success,
    /// or a <see cref="NotFoundResult"/> if item not found.
    /// </returns>
    [HttpGet("Items/{itemId}/Images/{imageType}/{imageIndex}")]
    [HttpHead("Items/{itemId}/Images/{imageType}/{imageIndex}", Name = "HeadItemImageByIndex")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesImageFile]
    public async Task<ActionResult> GetItemImageByIndex(
        [FromRoute, Required] Guid itemId,
        [FromRoute, Required] ImageType imageType,
        [FromRoute] int imageIndex,
        [FromQuery] int? maxWidth,
        [FromQuery] int? maxHeight,
        [FromQuery] int? width,
        [FromQuery] int? height,
        [FromQuery] int? quality,
        [FromQuery] int? fillWidth,
        [FromQuery] int? fillHeight,
        [FromQuery] string? tag,
        [FromQuery] ImageFormat? format,
        [FromQuery] double? percentPlayed,
        [FromQuery] int? unplayedCount,
        [FromQuery] int? blur,
        [FromQuery] string? backgroundColor,
        [FromQuery] string? foregroundLayer)
    {
        var item = _libraryManager.GetItemById<BaseItem>(itemId, User.GetUserId());
        if (item is null)
        {
            return NotFound();
        }

        return await GetImageInternal(
                new ImageRequest(itemId, imageType, imageIndex, tag, format),
                new ImageRenderOptions(maxWidth, maxHeight, percentPlayed, unplayedCount, width, height, quality, fillWidth, fillHeight, blur, backgroundColor, foregroundLayer),
                item)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Gets the item's image.
    /// </summary>
    /// <param name="itemId">Item id.</param>
    /// <param name="imageType">Image type.</param>
    /// <param name="maxWidth">The maximum image width to return.</param>
    /// <param name="maxHeight">The maximum image height to return.</param>
    /// <param name="width">The fixed image width to return.</param>
    /// <param name="height">The fixed image height to return.</param>
    /// <param name="quality">Optional. Quality setting, from 0-100. Defaults to 90 and should suffice in most cases.</param>
    /// <param name="fillWidth">Width of box to fill.</param>
    /// <param name="fillHeight">Height of box to fill.</param>
    /// <param name="tag">Optional. Supply the cache tag from the item object to receive strong caching headers.</param>
    /// <param name="format">Determines the output format of the image - original,gif,jpg,png.</param>
    /// <param name="percentPlayed">Optional. Percent to render for the percent played overlay.</param>
    /// <param name="unplayedCount">Optional. Unplayed count overlay to render.</param>
    /// <param name="blur">Optional. Blur image.</param>
    /// <param name="backgroundColor">Optional. Apply a background color for transparent images.</param>
    /// <param name="foregroundLayer">Optional. Apply a foreground layer on top of the image.</param>
    /// <param name="imageIndex">Image index.</param>
    /// <response code="200">Image stream returned.</response>
    /// <response code="404">Item not found.</response>
    /// <returns>
    /// A <see cref="FileStreamResult"/> containing the file stream on success,
    /// or a <see cref="NotFoundResult"/> if item not found.
    /// </returns>
    [HttpGet("Items/{itemId}/Images/{imageType}/{imageIndex}/{tag}/{format}/{maxWidth}/{maxHeight}/{percentPlayed}/{unplayedCount}")]
    [HttpHead("Items/{itemId}/Images/{imageType}/{imageIndex}/{tag}/{format}/{maxWidth}/{maxHeight}/{percentPlayed}/{unplayedCount}", Name = "HeadItemImage2")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesImageFile]
    public async Task<ActionResult> GetItemImage2(
        [FromRoute, Required] Guid itemId,
        [FromRoute, Required] ImageType imageType,
        [FromRoute, Required] int maxWidth,
        [FromRoute, Required] int maxHeight,
        [FromQuery] int? width,
        [FromQuery] int? height,
        [FromQuery] int? quality,
        [FromQuery] int? fillWidth,
        [FromQuery] int? fillHeight,
        [FromRoute, Required] string tag,
        [FromRoute, Required] ImageFormat format,
        [FromRoute, Required] double percentPlayed,
        [FromRoute, Required] int unplayedCount,
        [FromQuery] int? blur,
        [FromQuery] string? backgroundColor,
        [FromQuery] string? foregroundLayer,
        [FromRoute, Required] int imageIndex)
    {
        var item = _libraryManager.GetItemById<BaseItem>(itemId, User.GetUserId());
        if (item is null)
        {
            return NotFound();
        }

        return await GetImageInternal(
                new ImageRequest(itemId, imageType, imageIndex, tag, format),
                new ImageRenderOptions(maxWidth, maxHeight, percentPlayed, unplayedCount, width, height, quality, fillWidth, fillHeight, blur, backgroundColor, foregroundLayer),
                item)
            .ConfigureAwait(false);
    }
}
