using System;
using System.Linq;
using Jellyfin.Api.Helpers;
using Jellyfin.Api.ModelBinders;
using Jellyfin.Data.Enums;
using Jellyfin.Extensions;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Globalization;
using MediaBrowser.Model.Querying;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Api.Controllers;

public partial class FilterController
{
    private static bool IsSingleMusicType(BaseItemKind[] includeItemTypes)
    {
        return includeItemTypes.Length == 1
            && (includeItemTypes[0] == BaseItemKind.MusicAlbum
                || includeItemTypes[0] == BaseItemKind.MusicVideo
                || includeItemTypes[0] == BaseItemKind.MusicArtist
                || includeItemTypes[0] == BaseItemKind.Audio);
    }

    private static bool HasVideoStreamTypes(BaseItemKind[] includeItemTypes)
    {
        return includeItemTypes.Contains(BaseItemKind.Movie)
            || includeItemTypes.Contains(BaseItemKind.Series)
            || includeItemTypes.Contains(BaseItemKind.Season)
            || includeItemTypes.Contains(BaseItemKind.Episode);
    }

    private NameValuePair[] GetLanguageOptions(MediaStreamType streamType, InternalItemsQuery streamLanguageQuery)
    {
        return _libraryManager
            .GetMediaStreamLanguages(streamType, streamLanguageQuery)
            .Select(language =>
            {
                var culture = _localization.FindLanguageInfo(language);
                return new NameValuePair
                {
                    Name = culture is null ? language : $"{culture.DisplayName} ({language})",
                    Value = language
                };
            })
            .OrderBy(l => l.Name)
            .ToArray();
    }

    private NameGuidPair[] GetGenreOptions(BaseItemKind[] includeItemTypes, InternalItemsQuery genreQuery)
    {
        if (IsSingleMusicType(includeItemTypes))
        {
            return _libraryManager.GetMusicGenres(genreQuery).Items.Select(i => new NameGuidPair
            {
                Name = i.Item.Name,
                Id = i.Item.Id
            }).ToArray();
        }
        else
        {
            return _libraryManager.GetGenres(genreQuery).Items.Select(i => new NameGuidPair
            {
                Name = i.Item.Name,
                Id = i.Item.Id
            }).ToArray();
        }
    }

    private static bool IsNotSingleTrailerOrProgram(BaseItemKind[] includeItemTypes)
    {
        return includeItemTypes.Length != 1
            || !(includeItemTypes[0] == BaseItemKind.Trailer
                 || includeItemTypes[0] == BaseItemKind.Program);
    }

    private static bool IsSingleTrailerOrProgram(BaseItemKind[] includeItemTypes)
    {
        return includeItemTypes.Length == 1
            && (includeItemTypes[0] == BaseItemKind.Trailer
                || includeItemTypes[0] == BaseItemKind.Program);
    }

    private static bool IsRecursiveOrCollectionParent(bool? recursive, BaseItem? parentItem)
    {
        return (recursive ?? true) || parentItem is UserView || parentItem is ICollectionFolder;
    }

    private static bool IsShowWithoutEpisodeType(BaseItemKind[] includeItemTypes)
    {
        return (includeItemTypes.Contains(BaseItemKind.Series) || includeItemTypes.Contains(BaseItemKind.Season))
            && !includeItemTypes.Contains(BaseItemKind.Episode);
    }
}
