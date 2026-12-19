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

/// <summary>
/// Filters controller.
/// </summary>
[Route("")]
[Authorize]
public partial class FilterController : BaseJellyfinApiController
{
    private readonly ILibraryManager _libraryManager;
    private readonly IUserManager _userManager;
    private readonly ILocalizationManager _localization;

    /// <summary>
    /// Initializes a new instance of the <see cref="FilterController"/> class.
    /// </summary>
    /// <param name="libraryManager">Instance of the <see cref="ILibraryManager"/> interface.</param>
    /// <param name="userManager">Instance of the <see cref="IUserManager"/> interface.</param>
    /// <param name="localization">Instance of the <see cref="ILocalizationManager"/> interface.</param>
    public FilterController(ILibraryManager libraryManager, IUserManager userManager, ILocalizationManager localization)
    {
        _libraryManager = libraryManager;
        _userManager = userManager;
        _localization = localization;
    }

    /// <summary>
    /// Gets legacy query filters.
    /// </summary>
    /// <param name="userId">Optional. User id.</param>
    /// <param name="parentId">Optional. Parent id.</param>
    /// <param name="includeItemTypes">Optional. If specified, results will be filtered based on item type. This allows multiple, comma delimited.</param>
    /// <param name="mediaTypes">Optional. Filter by MediaType. Allows multiple, comma delimited.</param>
    /// <response code="200">Legacy filters retrieved.</response>
    /// <returns>Legacy query filters.</returns>
    [HttpGet("Items/Filters")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<QueryFiltersLegacy> GetQueryFiltersLegacy(
        [FromQuery] Guid? userId,
        [FromQuery] Guid? parentId,
        [FromQuery, ModelBinder(typeof(CommaDelimitedCollectionModelBinder))] BaseItemKind[] includeItemTypes,
        [FromQuery, ModelBinder(typeof(CommaDelimitedCollectionModelBinder))] MediaType[] mediaTypes)
    {
        userId = RequestHelpers.GetUserId(User, userId);
        var user = userId.IsNullOrEmpty()
            ? null
            : _userManager.GetUserById(userId.Value);

        BaseItem? item = null;
        if (IsNotSingleTrailerOrProgram(includeItemTypes))
        {
            item = _libraryManager.GetParentItem(parentId, user?.Id);
        }

        if (item is not Folder folder)
        {
            return new QueryFiltersLegacy();
        }

        var query = new InternalItemsQuery(user)
        {
            MediaTypes = mediaTypes,
            IncludeItemTypes = includeItemTypes,
            Recursive = true,
            EnableTotalRecordCount = false,
            AncestorIds = [folder.Id],
            DtoOptions = new DtoOptions
            {
                Fields = [],
                EnableImages = false,
                EnableUserData = false
            }
        };

        return _libraryManager.GetQueryFiltersLegacy(query);
    }

    /// <summary>
    /// Gets query filters.
    /// </summary>
    /// <param name="userId">Optional. User id.</param>
    /// <param name="parentId">Optional. Specify this to localize the search to a specific item or folder. Omit to use the root.</param>
    /// <param name="includeItemTypes">Optional. If specified, results will be filtered based on item type. This allows multiple, comma delimited.</param>
    /// <param name="isAiring">Optional. Is item airing.</param>
    /// <param name="isMovie">Optional. Is item movie.</param>
    /// <param name="isSports">Optional. Is item sports.</param>
    /// <param name="isKids">Optional. Is item kids.</param>
    /// <param name="isNews">Optional. Is item news.</param>
    /// <param name="isSeries">Optional. Is item series.</param>
    /// <param name="recursive">Optional. Search recursive.</param>
    /// <response code="200">Filters retrieved.</response>
    /// <returns>Query filters.</returns>
    [HttpGet("Items/Filters2")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<QueryFilters> GetQueryFilters(
        [FromQuery] Guid? userId,
        [FromQuery] Guid? parentId,
        [FromQuery, ModelBinder(typeof(CommaDelimitedCollectionModelBinder))] BaseItemKind[] includeItemTypes,
        [FromQuery] bool? isAiring,
        [FromQuery] bool? isMovie,
        [FromQuery] bool? isSports,
        [FromQuery] bool? isKids,
        [FromQuery] bool? isNews,
        [FromQuery] bool? isSeries,
        [FromQuery] bool? recursive)
    {
        userId = RequestHelpers.GetUserId(User, userId);
        var user = userId.IsNullOrEmpty()
            ? null
            : _userManager.GetUserById(userId.Value);

        BaseItem? parentItem = null;
        if (IsSingleTrailerOrProgram(includeItemTypes))
        {
            parentItem = null;
        }
        else if (parentId.HasValue)
        {
            parentItem = _libraryManager.GetItemById<BaseItem>(parentId.Value);
        }

        var filters = new QueryFilters();
        var genreQuery = new InternalItemsQuery(user)
        {
            IncludeItemTypes = includeItemTypes,
            DtoOptions = new DtoOptions
            {
                Fields = Array.Empty<ItemFields>(),
                EnableImages = false,
                EnableUserData = false
            },
            IsAiring = isAiring,
            IsMovie = isMovie,
            IsSports = isSports,
            IsKids = isKids,
            IsNews = isNews,
            IsSeries = isSeries
        };

        var streamLanguageQuery = new InternalItemsQuery(user)
        {
            // It's possible that different langauges are only available on alternative versions.
            // To fetch them all, owned items are included.
            IncludeOwnedItems = true,
            IncludeItemTypes = includeItemTypes,
            DtoOptions = new DtoOptions
            {
                Fields = Array.Empty<ItemFields>(),
                EnableImages = false,
                EnableUserData = false
            },
            IsAiring = isAiring,
            IsMovie = isMovie,
            IsSports = isSports,
            IsKids = isKids,
            IsNews = isNews,
            IsSeries = isSeries
        };

        var tagQuery = new InternalItemsQuery(user)
        {
            IncludeItemTypes = includeItemTypes,
            DtoOptions = new DtoOptions
            {
                Fields = Array.Empty<ItemFields>(),
                EnableImages = false,
                EnableUserData = false
            },
            IsAiring = isAiring,
            IsMovie = isMovie,
            IsSports = isSports,
            IsKids = isKids,
            IsNews = isNews,
            IsSeries = isSeries
        };

        var filterContext = new FilterQueryContext(includeItemTypes, recursive, parentItem, genreQuery, streamLanguageQuery, tagQuery);
        return GetQueryFiltersResult(filterContext, filters);
    }

    private QueryFilters GetQueryFiltersResult(FilterQueryContext context, QueryFilters filters)
    {
        if (IsRecursiveOrCollectionParent(context.Recursive, context.ParentItem))
        {
            var ancestorIds = context.ParentItem is null ? Array.Empty<Guid>() : new[] { context.ParentItem.Id };
            context.GenreQuery.AncestorIds = ancestorIds;
            context.StreamLanguageQuery.AncestorIds = ancestorIds;
            context.TagQuery.AncestorIds = ancestorIds;
        }
        else
        {
            context.GenreQuery.Parent = context.ParentItem;
            context.StreamLanguageQuery.Parent = context.ParentItem;
            context.TagQuery.Parent = context.ParentItem;
        }

        if (IsShowWithoutEpisodeType(context.IncludeItemTypes))
        {
            // streams are joined on epsiodes not shows or seasons
            context.StreamLanguageQuery.IncludeItemTypes = [.. context.IncludeItemTypes, BaseItemKind.Episode];
        }

        filters.Genres = GetGenreOptions(context.IncludeItemTypes, context.GenreQuery);

        filters.Tags = _libraryManager.GetTagNames(context.TagQuery);

        if (HasVideoStreamTypes(context.IncludeItemTypes))
        {
            filters.AudioLanguages = GetLanguageOptions(MediaStreamType.Audio, context.StreamLanguageQuery);
            filters.SubtitleLanguages = GetLanguageOptions(MediaStreamType.Subtitle, context.StreamLanguageQuery);
        }

        return filters;
    }

    private readonly record struct FilterQueryContext(BaseItemKind[] IncludeItemTypes, bool? Recursive, BaseItem? ParentItem, InternalItemsQuery GenreQuery, InternalItemsQuery StreamLanguageQuery, InternalItemsQuery TagQuery);
}
