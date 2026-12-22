#nullable disable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Mime;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Drawing;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.MediaInfo;
using MediaBrowser.Model.Net;
using MediaBrowser.Model.Providers;
using Microsoft.Extensions.Logging;

namespace MediaBrowser.Providers.Manager
{
    /// <content>
    /// Downloading several images of one type from remote providers.
    /// </content>
    public partial class ItemImageProvider
    {
        private async Task DownloadMultiImages(BaseItem item, MultiImageDownloadParts parts, CancellationToken cancellationToken)
        {
            foreach (var image in parts.Images.Where(i => i.Type == parts.ImageType))
            {
                if (item.GetImages(parts.ImageType).Count() >= parts.Limit)
                {
                    break;
                }

                if (IsNarrowerThan(image, parts.MinWidth))
                {
                    continue;
                }

                var url = image.Url;

                if (EnableImageStub(item))
                {
                    SaveImageStub(item, parts.ImageType, new[] { url });
                    parts.Result.UpdateType |= ItemUpdateType.ImageUpdate;
                    continue;
                }

                try
                {
                    using var response = await parts.Provider.GetImageResponse(url, cancellationToken).ConfigureAwait(false);

                    // Sometimes providers send back bad urls. Just move to the next image
                    if (IsIgnoredStatusCode(response))
                    {
                        _logger.LogDebug("{Url} returned {StatusCode}, ignoring", url, response.StatusCode);
                        continue;
                    }

                    if (!response.IsSuccessStatusCode)
                    {
                        _logger.LogWarning("{Url} returned {StatusCode}, skipping all remaining requests", url, response.StatusCode);
                        break;
                    }

                    // If there's already an image of the same file size, skip it unless doing a full refresh
                    if (IsSameSizeImageAlreadySaved(item, parts.ImageType, parts.RefreshOptions, response))
                    {
                        continue;
                    }

                    await SaveImageResponse(item, response, parts.ImageType, cancellationToken).ConfigureAwait(false);

                    parts.Result.UpdateType |= ItemUpdateType.ImageUpdate;
                }
                catch (HttpRequestException)
                {
                    break;
                }
            }
        }

        private bool IsSameSizeImageAlreadySaved(BaseItem item, ImageType imageType, ImageRefreshOptions refreshOptions, HttpResponseMessage response)
        {
            if (response.Content.Headers.ContentLength.HasValue && !refreshOptions.IsReplacingImage(imageType))
            {
                try
                {
                    if (item.GetImages(imageType).Any(i => _fileSystem.GetFileInfo(i.Path).Length == response.Content.Headers.ContentLength.Value))
                    {
                        response.Content.Dispose();
                        return true;
                    }
                }
                catch (IOException ex)
                {
                    _logger.LogError(ex, "Error examining images");
                }
            }

            return false;
        }

        private static bool IsNarrowerThan(RemoteImageInfo image, int minWidth)
        {
            return image.Width.HasValue && image.Width.Value < minWidth;
        }

        private readonly record struct MultiImageDownloadParts(ImageType ImageType, ImageRefreshOptions RefreshOptions, int Limit, IRemoteImageProvider Provider, RefreshResult Result, IEnumerable<RemoteImageInfo> Images, int MinWidth);
    }
}
