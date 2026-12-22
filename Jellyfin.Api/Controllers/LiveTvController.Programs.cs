using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Net.Mime;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Api.Attributes;
using Jellyfin.Api.Extensions;
using Jellyfin.Api.Helpers;
using Jellyfin.Api.ModelBinders;
using Jellyfin.Api.Models.LiveTvDtos;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Extensions;
using MediaBrowser.Common.Api;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Streaming;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.LiveTv;
using MediaBrowser.Model.Net;
using MediaBrowser.Model.Querying;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Api.Controllers;

public partial class LiveTvController
{
    /// <summary>
    /// Gets available live tv epgs.
    /// </summary>
    /// <param name="channelIds">The channels to return guide information for.</param>
    /// <param name="userId">Optional. Filter by user id.</param>
    /// <param name="minStartDate">Optional. The minimum premiere start date.</param>
    /// <param name="hasAired">Optional. Filter by programs that have completed airing, or not.</param>
    /// <param name="isAiring">Optional. Filter by programs that are currently airing, or not.</param>
    /// <param name="maxStartDate">Optional. The maximum premiere start date.</param>
    /// <param name="minEndDate">Optional. The minimum premiere end date.</param>
    /// <param name="maxEndDate">Optional. The maximum premiere end date.</param>
    /// <param name="isMovie">Optional. Filter for movies.</param>
    /// <param name="isSeries">Optional. Filter for series.</param>
    /// <param name="isNews">Optional. Filter for news.</param>
    /// <param name="isKids">Optional. Filter for kids.</param>
    /// <param name="isSports">Optional. Filter for sports.</param>
    /// <param name="startIndex">Optional. The record index to start at. All items with a lower index will be dropped from the results.</param>
    /// <param name="limit">Optional. The maximum number of records to return.</param>
    /// <param name="sortBy">Optional. Specify one or more sort orders, comma delimited. Options: Name, StartDate.</param>
    /// <param name="sortOrder">Sort Order - Ascending,Descending.</param>
    /// <param name="genres">The genres to return guide information for.</param>
    /// <param name="genreIds">The genre ids to return guide information for.</param>
    /// <param name="enableImages">Optional. Include image information in output.</param>
    /// <param name="imageTypeLimit">Optional. The max number of images to return, per image type.</param>
    /// <param name="enableImageTypes">Optional. The image types to include in the output.</param>
    /// <param name="enableUserData">Optional. Include user data.</param>
    /// <param name="seriesTimerId">Optional. Filter by series timer id.</param>
    /// <param name="librarySeriesId">Optional. Filter by library series id.</param>
    /// <param name="fields">Optional. Specify additional fields of information to return in the output.</param>
    /// <param name="enableTotalRecordCount">Retrieve total record count.</param>
    /// <response code="200">Live tv epgs returned.</response>
    /// <returns>
    /// A <see cref="Task"/> containing a <see cref="OkResult"/> which contains the live tv epgs.
    /// </returns>
    [HttpGet("Programs")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [Authorize(Policy = Policies.LiveTvAccess)]
    public async Task<ActionResult<QueryResult<BaseItemDto>>> GetLiveTvPrograms(
        [FromQuery, ModelBinder(typeof(CommaDelimitedCollectionModelBinder))] Guid[] channelIds,
        [FromQuery] Guid? userId,
        [FromQuery] DateTime? minStartDate,
        [FromQuery] bool? hasAired,
        [FromQuery] bool? isAiring,
        [FromQuery] DateTime? maxStartDate,
        [FromQuery] DateTime? minEndDate,
        [FromQuery] DateTime? maxEndDate,
        [FromQuery] bool? isMovie,
        [FromQuery] bool? isSeries,
        [FromQuery] bool? isNews,
        [FromQuery] bool? isKids,
        [FromQuery] bool? isSports,
        [FromQuery] int? startIndex,
        [FromQuery] int? limit,
        [FromQuery, ModelBinder(typeof(CommaDelimitedCollectionModelBinder))] ItemSortBy[] sortBy,
        [FromQuery, ModelBinder(typeof(CommaDelimitedCollectionModelBinder))] SortOrder[] sortOrder,
        [FromQuery, ModelBinder(typeof(PipeDelimitedCollectionModelBinder))] string[] genres,
        [FromQuery, ModelBinder(typeof(CommaDelimitedCollectionModelBinder))] Guid[] genreIds,
        [FromQuery] bool? enableImages,
        [FromQuery] int? imageTypeLimit,
        [FromQuery, ModelBinder(typeof(CommaDelimitedCollectionModelBinder))] ImageType[] enableImageTypes,
        [FromQuery] bool? enableUserData,
        [FromQuery] string? seriesTimerId,
        [FromQuery] Guid? librarySeriesId,
        [FromQuery, ModelBinder(typeof(CommaDelimitedCollectionModelBinder))] ItemFields[] fields,
        [FromQuery] bool enableTotalRecordCount = true)
    {
        userId = RequestHelpers.GetUserId(User, userId);
        var user = userId.IsNullOrEmpty()
            ? null
            : _userManager.GetUserById(userId.Value);

        var query = new InternalItemsQuery(user)
        {
            ChannelIds = channelIds,
            HasAired = hasAired,
            IsAiring = isAiring,
            EnableTotalRecordCount = enableTotalRecordCount,
            MinStartDate = minStartDate,
            MinEndDate = minEndDate,
            MaxStartDate = maxStartDate,
            MaxEndDate = maxEndDate,
            StartIndex = startIndex,
            Limit = limit,
            OrderBy = RequestHelpers.GetOrderBy(sortBy, sortOrder),
            IsNews = isNews,
            IsMovie = isMovie,
            IsSeries = isSeries,
            IsKids = isKids,
            IsSports = isSports,
            SeriesTimerId = seriesTimerId,
            Genres = genres,
            GenreIds = genreIds
        };

        if (!librarySeriesId.IsNullOrEmpty())
        {
            query.IsSeries = true;

            var series = _libraryManager.GetItemById<Series>(librarySeriesId.Value);
            if (series is not null)
            {
                query.Name = series.Name;
            }
        }

        var dtoOptions = new DtoOptions { Fields = fields }
            .AddAdditionalDtoOptions(new DtoExtensions.ImageOptions(enableImages, enableUserData, imageTypeLimit), enableImageTypes);
        return await _liveTvManager.GetPrograms(query, dtoOptions, CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>
    /// Gets available live tv epgs.
    /// </summary>
    /// <param name="body">Request body.</param>
    /// <response code="200">Live tv epgs returned.</response>
    /// <returns>
    /// A <see cref="Task"/> containing a <see cref="OkResult"/> which contains the live tv epgs.
    /// </returns>
    [HttpPost("Programs")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [Authorize(Policy = Policies.LiveTvAccess)]
    public async Task<ActionResult<QueryResult<BaseItemDto>>> GetPrograms([FromBody] GetProgramsDto body)
    {
        var user = body.UserId.IsNullOrEmpty() ? null : _userManager.GetUserById(body.UserId.Value);

        var query = CreateProgramsQuery(user, body);

        ApplyLibrarySeries(query, body.LibrarySeriesId);

        var dtoOptions = new DtoOptions { Fields = body.Fields ?? [] }
            .AddAdditionalDtoOptions(new DtoExtensions.ImageOptions(body.EnableImages, body.EnableUserData, body.ImageTypeLimit), body.EnableImageTypes ?? []);
        return await _liveTvManager.GetPrograms(query, dtoOptions, CancellationToken.None).ConfigureAwait(false);
    }

    private static InternalItemsQuery CreateProgramsQuery(User? user, GetProgramsDto body)
    {
        return new InternalItemsQuery(user)
        {
            ChannelIds = body.ChannelIds ?? [],
            HasAired = body.HasAired,
            IsAiring = body.IsAiring,
            EnableTotalRecordCount = body.EnableTotalRecordCount,
            MinStartDate = body.MinStartDate,
            MinEndDate = body.MinEndDate,
            MaxStartDate = body.MaxStartDate,
            MaxEndDate = body.MaxEndDate,
            StartIndex = body.StartIndex,
            Limit = body.Limit,
            OrderBy = RequestHelpers.GetOrderBy(body.SortBy ?? [], body.SortOrder ?? []),
            IsNews = body.IsNews,
            IsMovie = body.IsMovie,
            IsSeries = body.IsSeries,
            IsKids = body.IsKids,
            IsSports = body.IsSports,
            SeriesTimerId = body.SeriesTimerId,
            Genres = body.Genres ?? [],
            GenreIds = body.GenreIds ?? []
        };
    }

    private void ApplyLibrarySeries(InternalItemsQuery query, Guid? librarySeriesId)
    {
        if (!librarySeriesId.IsNullOrEmpty())
        {
            query.IsSeries = true;

            var series = _libraryManager.GetItemById<Series>(librarySeriesId.Value);
            if (series is not null)
            {
                query.Name = series.Name;
            }
        }
    }

    /// <summary>
    /// Gets recommended live tv epgs.
    /// </summary>
    /// <param name="userId">Optional. filter by user id.</param>
    /// <param name="startIndex">Optional. The record index to start at. All items with a lower index will be dropped from the results.</param>
    /// <param name="limit">Optional. The maximum number of records to return.</param>
    /// <param name="isAiring">Optional. Filter by programs that are currently airing, or not.</param>
    /// <param name="hasAired">Optional. Filter by programs that have completed airing, or not.</param>
    /// <param name="isSeries">Optional. Filter for series.</param>
    /// <param name="isMovie">Optional. Filter for movies.</param>
    /// <param name="isNews">Optional. Filter for news.</param>
    /// <param name="isKids">Optional. Filter for kids.</param>
    /// <param name="isSports">Optional. Filter for sports.</param>
    /// <param name="enableImages">Optional. Include image information in output.</param>
    /// <param name="imageTypeLimit">Optional. The max number of images to return, per image type.</param>
    /// <param name="enableImageTypes">Optional. The image types to include in the output.</param>
    /// <param name="genreIds">The genres to return guide information for.</param>
    /// <param name="fields">Optional. Specify additional fields of information to return in the output.</param>
    /// <param name="enableUserData">Optional. include user data.</param>
    /// <param name="enableTotalRecordCount">Retrieve total record count.</param>
    /// <response code="200">Recommended epgs returned.</response>
    /// <returns>A <see cref="OkResult"/> containing the queryresult of recommended epgs.</returns>
    [HttpGet("Programs/Recommended")]
    [Authorize(Policy = Policies.LiveTvAccess)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<QueryResult<BaseItemDto>>> GetRecommendedPrograms(
        [FromQuery] Guid? userId,
        [FromQuery] int? startIndex,
        [FromQuery] int? limit,
        [FromQuery] bool? isAiring,
        [FromQuery] bool? hasAired,
        [FromQuery] bool? isSeries,
        [FromQuery] bool? isMovie,
        [FromQuery] bool? isNews,
        [FromQuery] bool? isKids,
        [FromQuery] bool? isSports,
        [FromQuery] bool? enableImages,
        [FromQuery] int? imageTypeLimit,
        [FromQuery, ModelBinder(typeof(CommaDelimitedCollectionModelBinder))] ImageType[] enableImageTypes,
        [FromQuery, ModelBinder(typeof(CommaDelimitedCollectionModelBinder))] Guid[] genreIds,
        [FromQuery, ModelBinder(typeof(CommaDelimitedCollectionModelBinder))] ItemFields[] fields,
        [FromQuery] bool? enableUserData,
        [FromQuery] bool enableTotalRecordCount = true)
    {
        userId = RequestHelpers.GetUserId(User, userId);
        var user = userId.IsNullOrEmpty()
            ? null
            : _userManager.GetUserById(userId.Value);

        var query = new InternalItemsQuery(user)
        {
            IsAiring = isAiring,
            StartIndex = startIndex,
            Limit = limit,
            HasAired = hasAired,
            IsSeries = isSeries,
            IsMovie = isMovie,
            IsKids = isKids,
            IsNews = isNews,
            IsSports = isSports,
            EnableTotalRecordCount = enableTotalRecordCount,
            GenreIds = genreIds
        };

        var dtoOptions = new DtoOptions { Fields = fields }
            .AddAdditionalDtoOptions(new DtoExtensions.ImageOptions(enableImages, enableUserData, imageTypeLimit), enableImageTypes);
        return await _liveTvManager.GetRecommendedProgramsAsync(query, dtoOptions, CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>
    /// Gets a live tv program.
    /// </summary>
    /// <param name="programId">Program id.</param>
    /// <param name="userId">Optional. Attach user data.</param>
    /// <response code="200">Program returned.</response>
    /// <response code="404">Program not found.</response>
    /// <returns>An <see cref="OkResult"/> containing the livetv program.</returns>
    [HttpGet("Programs/{programId}")]
    [Authorize(Policy = Policies.LiveTvAccess)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<BaseItemDto>> GetProgram(
        [FromRoute, Required] string programId,
        [FromQuery] Guid? userId)
    {
        userId = RequestHelpers.GetUserId(User, userId);
        var user = userId.IsNullOrEmpty()
            ? null
            : _userManager.GetUserById(userId.Value);
        var result = await _liveTvManager.GetProgram(programId, CancellationToken.None, user).ConfigureAwait(false);

        if (result is null)
        {
            return NotFound();
        }

        return Ok(result);
    }
}
