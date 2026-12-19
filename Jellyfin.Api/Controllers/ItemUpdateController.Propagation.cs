using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Api.Controllers;

public partial class ItemUpdateController
{
    private async Task PropagateToDescendantsAsync(BaseItem item, RatingPropagationContext context)
    {
        if (item is Series rseries)
        {
            await PropagateToSeriesAsync(rseries, context).ConfigureAwait(false);
        }
        else if (item is Season season)
        {
            await PropagateToSeasonAsync(season, context).ConfigureAwait(false);
        }
        else if (item is MusicAlbum album)
        {
            await PropagateToAlbumAsync(album, context).ConfigureAwait(false);
        }
    }

    private async Task PropagateToSeriesAsync(Series rseries, RatingPropagationContext context)
    {
        foreach (var season in rseries.Children.OfType<Season>())
        {
            season.SeriesName = rseries.Name;

            var previousSeasonOfficialRating = season.OfficialRating;
            var previousSeasonCustomRating = season.CustomRating;
            await PropagateRatingsAndTagsAsync(season, new RatingChange(context.PreviousOfficialRating, context.Request.OfficialRating, context.PreviousCustomRating, context.Request.CustomRating), context).ConfigureAwait(false);

            foreach (var ep in season.Children.OfType<Episode>())
            {
                ep.SeriesName = rseries.Name;

                await PropagateRatingsAndTagsAsync(ep, new RatingChange(previousSeasonOfficialRating, season.OfficialRating, previousSeasonCustomRating, season.CustomRating), context).ConfigureAwait(false);
            }
        }
    }

    private async Task PropagateToSeasonAsync(Season season, RatingPropagationContext context)
    {
        foreach (var ep in season.Children.OfType<Episode>())
        {
            ep.SeasonName = season.Name;

            await PropagateRatingsAndTagsAsync(ep, new RatingChange(context.PreviousOfficialRating, context.Request.OfficialRating, context.PreviousCustomRating, context.Request.CustomRating), context).ConfigureAwait(false);
        }
    }

    private async Task PropagateToAlbumAsync(MusicAlbum album, RatingPropagationContext context)
    {
        foreach (BaseItem track in album.Children)
        {
            await PropagateRatingsAndTagsAsync(track, new RatingChange(context.PreviousOfficialRating, context.Request.OfficialRating, context.PreviousCustomRating, context.Request.CustomRating), context).ConfigureAwait(false);
        }
    }

    private async Task PropagateRatingsAndTagsAsync(BaseItem child, RatingChange change, RatingPropagationContext context)
    {
        if (!child.LockedFields.Contains(MetadataField.OfficialRating))
        {
            child.OfficialRating = GetPropagatedRating(child.OfficialRating, change.PreviousOfficialRating, change.NewOfficialRating);
        }

        child.CustomRating = GetPropagatedRating(child.CustomRating, change.PreviousCustomRating, change.NewCustomRating);

        if (!child.LockedFields.Contains(MetadataField.Tags))
        {
            child.Tags = child.Tags.Concat(context.AddedTags).Except(context.RemovedTags).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }

        child.OnMetadataChanged();
        await child.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>
    /// Gets the rating a child should carry after its parent's rating changed from <paramref name="previousRating"/>
    /// to <paramref name="newRating"/>: a child with no rating, or the parent's previous one, follows the parent.
    /// A child with a rating of its own, or any child when the parent's rating did not change, keeps its rating.
    /// </summary>
    private static string? GetPropagatedRating(string? childRating, string? previousRating, string? newRating)
    {
        if (string.Equals(previousRating ?? string.Empty, newRating ?? string.Empty, StringComparison.OrdinalIgnoreCase))
        {
            return childRating;
        }

        return string.IsNullOrEmpty(childRating) || string.Equals(childRating, previousRating, StringComparison.OrdinalIgnoreCase)
            ? newRating
            : childRating;
    }

    private readonly record struct RatingChange(string? PreviousOfficialRating, string? NewOfficialRating, string? PreviousCustomRating, string? NewCustomRating);

    private readonly record struct RatingPropagationContext(BaseItemDto Request, string? PreviousOfficialRating, string? PreviousCustomRating, List<string> AddedTags, List<string> RemovedTags);
}
