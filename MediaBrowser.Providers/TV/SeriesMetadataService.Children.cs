using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Extensions;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace MediaBrowser.Providers.TV;

public partial class SeriesMetadataService
{
    /// <summary>
    /// Reconciles seasons and episodes with the series' finalized state.
    /// </summary>
    /// <remarks>
    /// The series' presentation unique key can change during a refresh once provider ids become
    /// available - notably with <c>EnableAutomaticSeriesGrouping</c>, where the key is derived from
    /// the provider id and the owning libraries instead of the (immutable) item id. Seasons and
    /// episodes cache this value in <see cref="IHasSeries.SeriesPresentationUniqueKey"/> and are
    /// matched to (and displayed under) the series by it, so any child left with a stale key - or an
    /// episode not yet linked to a freshly created season - stays hidden until a later scan. Syncing
    /// them against the series here lets everything appear within a single scan.
    /// </remarks>
    /// <param name="series">The series.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The async task.</returns>
    private async Task UpdateSeriesChildrenInfoAsync(Series series, CancellationToken cancellationToken)
    {
        // Reload children so episode numbers / seasons persisted earlier in the refresh are seen.
        series.Children = null;
        var seriesKey = series.GetPresentationUniqueKey();
        var children = series.GetRecursiveChildren(i => i is Season || i is Episode);
        var seasons = children.OfType<Season>().ToList();

        foreach (var child in children)
        {
            var updateType = ItemUpdateType.None;

            if (child is IHasSeries hasSeries
                && !string.Equals(hasSeries.SeriesPresentationUniqueKey, seriesKey, StringComparison.Ordinal))
            {
                hasSeries.SeriesPresentationUniqueKey = seriesKey;
                updateType |= ItemUpdateType.MetadataImport;
            }

            if (child is Episode episode)
            {
                updateType = SyncEpisodeSeasonId(episode, seasons, updateType);
            }

            if (updateType > ItemUpdateType.None)
            {
                await child.UpdateToRepositoryAsync(updateType, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static ItemUpdateType SyncEpisodeSeasonId(Episode episode, List<Season> seasons, ItemUpdateType updateType)
    {
        var seasonId = episode.FindSeasonId();
        if (seasonId.IsEmpty() && episode.ParentIndexNumber.HasValue)
        {
            seasonId = seasons.Find(s => s.IndexNumber == episode.ParentIndexNumber)?.Id ?? Guid.Empty;
        }

        if (!seasonId.IsEmpty() && !episode.SeasonId.Equals(seasonId))
        {
            episode.SeasonId = seasonId;
            updateType |= ItemUpdateType.MetadataImport;
        }

        return updateType;
    }

    private void RemoveObsoleteSeasons(Series series)
    {
        // TODO Legacy. It's not really "physical" seasons as any virtual seasons are always converted to non-virtual in CreateSeasonsAsync.
        var physicalSeasonNumbers = new HashSet<int>();
        var virtualSeasons = new List<Season>();
        foreach (var existingSeason in series.Children.OfType<Season>())
        {
            if (existingSeason.LocationType != LocationType.Virtual && existingSeason.IndexNumber.HasValue)
            {
                physicalSeasonNumbers.Add(existingSeason.IndexNumber.Value);
            }
            else if (existingSeason.LocationType == LocationType.Virtual)
            {
                virtualSeasons.Add(existingSeason);
            }
        }

        DeleteObsoleteVirtualSeasons(series, physicalSeasonNumbers, virtualSeasons);
    }

    private void DeleteObsoleteVirtualSeasons(Series series, HashSet<int> physicalSeasonNumbers, List<Season> virtualSeasons)
    {
        foreach (var virtualSeason in virtualSeasons)
        {
            var seasonNumber = virtualSeason.IndexNumber;
            // If there's a physical season with the same number or no episodes in the season, delete it
            if (IsObsoleteVirtualSeason(seasonNumber, physicalSeasonNumbers, virtualSeason))
            {
                Logger.LogInformation("Removing virtual season {SeasonNumber} in series {SeriesName}", virtualSeason.IndexNumber, series.Name);

                LibraryManager.DeleteItem(
                    virtualSeason,
                    new DeleteOptions
                    {
                        // Internal metadata paths are removed regardless of this.
                        DeleteFileLocation = false
                    },
                    false);
            }
        }
    }

    private static bool IsObsoleteVirtualSeason(int? seasonNumber, HashSet<int> physicalSeasonNumbers, Season virtualSeason)
    {
        return (seasonNumber.HasValue && physicalSeasonNumbers.Contains(seasonNumber.Value))
            || virtualSeason.GetEpisodes().Count == 0;
    }

    private static bool NeedsVirtualSeason(Episode episode, HashSet<Guid> physicalSeasonIds, HashSet<string> physicalSeasonPaths)
    {
        // Episode has a known season number, needs a season
        if (episode.ParentIndexNumber.HasValue)
        {
            return true;
        }

        // Episode has been processed and linked to a season, only needs a virtual season
        // if it isn't already linked to a known physical season by ID or path
        if (!episode.SeasonId.IsEmpty())
        {
            return !physicalSeasonIds.Contains(episode.SeasonId)
                && !physicalSeasonPaths.Contains(System.IO.Path.GetDirectoryName(episode.Path) ?? string.Empty);
        }

        // Episode not yet linked, check if it's in a physical season folder
        // If yes then skip it, processing not finished
        // If no then include it, needs Season Unknown
        var episodeDirectory = System.IO.Path.GetDirectoryName(episode.Path) ?? string.Empty;
        return !physicalSeasonPaths.Contains(episodeDirectory);
    }
}
