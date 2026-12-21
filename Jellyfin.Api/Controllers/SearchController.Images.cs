using System;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Api.Helpers;
using Jellyfin.Api.ModelBinders;
using Jellyfin.Data.Enums;
using Jellyfin.Extensions;
using MediaBrowser.Controller.Drawing;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Search;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Api.Controllers;

public partial class SearchController
{
    private void SetThumbImageInfo(SearchHint hint, BaseItem item)
    {
        var itemWithImage = item.HasImage(ImageType.Thumb) ? item : null;

        if (itemWithImage is null && item is Episode)
        {
            itemWithImage = GetParentWithImage<Series>(item, ImageType.Thumb);
        }

        itemWithImage ??= GetParentWithImage<BaseItem>(item, ImageType.Thumb);

        if (itemWithImage is not null)
        {
            var tag = _imageProcessor.GetImageCacheTag(itemWithImage, ImageType.Thumb);

            if (tag is not null)
            {
                hint.ThumbImageTag = tag;
                hint.ThumbImageItemId = itemWithImage.Id.ToString("N", CultureInfo.InvariantCulture);
            }
        }
    }

    private void SetBackdropImageInfo(SearchHint hint, BaseItem item)
    {
        var itemWithImage = (item.HasImage(ImageType.Backdrop) ? item : null)
            ?? GetParentWithImage<BaseItem>(item, ImageType.Backdrop);

        if (itemWithImage is not null)
        {
            var tag = _imageProcessor.GetImageCacheTag(itemWithImage, ImageType.Backdrop);

            if (tag is not null)
            {
                hint.BackdropImageTag = tag;
                hint.BackdropImageItemId = itemWithImage.Id.ToString("N", CultureInfo.InvariantCulture);
            }
        }
    }

    private T? GetParentWithImage<T>(BaseItem item, ImageType type)
        where T : BaseItem
    {
        return item.GetParents().OfType<T>().FirstOrDefault(i => i.HasImage(type));
    }
}
