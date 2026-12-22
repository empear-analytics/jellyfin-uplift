using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging;

namespace MediaBrowser.Providers.TV;

public partial class SeriesMetadataService
{
    internal static HashSet<string> GetPresentEpisodeIds(IEnumerable<Episode> episodes)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var episode in episodes)
        {
            if (episode.IsVirtualItem || episode.IsMissingEpisode)
            {
                continue;
            }

            CountProviderIds(episode, counts);
        }

        return [.. counts.Where(e => e.Value == 1).Select(e => e.Key)];
    }

    private static void CountProviderIds(Episode episode, Dictionary<string, int> counts)
    {
        foreach (var (provider, id) in episode.ProviderIds)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                continue;
            }

            var key = IdentityKey(provider, id);
            counts[key] = counts.GetValueOrDefault(key) + 1;
        }
    }

    internal static bool IsAlreadyPresent(Episode episode, HashSet<string> presentEpisodeIds)
    {
        foreach (var (provider, id) in episode.ProviderIds)
        {
            if (!string.IsNullOrWhiteSpace(id) && presentEpisodeIds.Contains(IdentityKey(provider, id)))
            {
                return true;
            }
        }

        return false;
    }

    private static string IdentityKey(string provider, string id) => provider + "=" + id;

    private void RemoveObsoleteEpisodes(Series series)
    {
        var episodes = series.GetEpisodes(null, new DtoOptions(), true)
                        .OfType<Episode>()
                        .ToList();

        // Matched across the whole series, not per season: the orders disagree about which season an episode
        // belongs to as readily as they disagree about its number.
        var presentEpisodeIds = GetPresentEpisodeIds(episodes);

        foreach (var seasonEpisodes in episodes.GroupBy(e => e.ParentIndexNumber))
        {
            List<Episode> nonPhysicalEpisodes = [];
            List<Episode> physicalEpisodes = [];
            foreach (var episode in seasonEpisodes)
            {
                if (episode.IsVirtualItem || episode.IsMissingEpisode)
                {
                    nonPhysicalEpisodes.Add(episode);
                    continue;
                }

                physicalEpisodes.Add(episode);
            }

            // Only consider non-physical episodes
            DeleteObsoleteNonPhysicalEpisodes(nonPhysicalEpisodes, physicalEpisodes, presentEpisodeIds);
        }
    }

    private void DeleteObsoleteNonPhysicalEpisodes(List<Episode> nonPhysicalEpisodes, List<Episode> physicalEpisodes, HashSet<string> presentEpisodeIds)
    {
        foreach (var episode in nonPhysicalEpisodes)
        {
            // Episodes without an episode number are practically orphaned and should be deleted
            if (!episode.IndexNumber.HasValue)
            {
                DeleteEpisode(episode, "it has no episode number");
                continue;
            }

            // Episodes with a physical equivalent should be deleted (they are no longer missing)
            if (physicalEpisodes.Any(e => e.ContainsEpisodeNumber(episode.IndexNumber.Value)))
            {
                DeleteEpisode(episode, "a physical episode has that number");
                continue;
            }

            if (IsAlreadyPresent(episode, presentEpisodeIds))
            {
                DeleteEpisode(episode, "the same episode is already present under another number");
            }
        }
    }

    private void DeleteEpisode(Episode episode, string reason)
    {
        Logger.LogInformation(
            "Removing virtual episode S{SeasonNumber}E{EpisodeNumber} in series {SeriesName}: {Reason}",
            episode.ParentIndexNumber,
            episode.IndexNumber,
            episode.SeriesName,
            reason);

        LibraryManager.DeleteItem(
            episode,
            new DeleteOptions
            {
                // Internal metadata paths are removed regardless of this.
                DeleteFileLocation = false
            },
            false);
    }
}
