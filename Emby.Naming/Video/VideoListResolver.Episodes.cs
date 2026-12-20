using System;
using System.Collections.Generic;
using Emby.Naming.TV;

namespace Emby.Naming.Video
{
    public partial class VideoListResolver
    {
        private List<VideoInfo> GetEpisodesGroupedByVersion(List<VideoInfo> videos)
        {
            if (videos.Count < 2)
            {
                return videos;
            }

            var result = new List<VideoInfo>();
            var groups = new Dictionary<string, List<VideoInfo>>(StringComparer.OrdinalIgnoreCase);

            for (var i = 0; i < videos.Count; i++)
            {
                var video = videos[i];
                var key = GetEpisodeVersionKey(video.Files[0].Path);

                if (key is null)
                {
                    result.Add(video);
                    continue;
                }

                if (!groups.TryGetValue(key, out var group))
                {
                    group = [];
                    groups[key] = group;
                }

                group.Add(video);
            }

            return MergeEpisodeGroups(result, groups);
        }

        private static List<VideoInfo> MergeEpisodeGroups(List<VideoInfo> result, Dictionary<string, List<VideoInfo>> groups)
        {
            foreach (var group in groups.Values)
            {
                if (group.Count == 1)
                {
                    result.Add(group[0]);
                    continue;
                }

                result.Add(OrganizeAlternateVersions(group));
            }

            return result;
        }

        private string? GetEpisodeVersionKey(string path)
        {
            // Optimistic expressions are guesses, so they are not consulted here: merging is destructive,
            // a file collapsed into the alternate versions of another one is no longer an episode of its own.
            var episodeResult = _episodePathParser.Parse(path, false, isOptimistic: false, fillExtendedInfo: false);
            if (!episodeResult.Success)
            {
                return null;
            }

            if (episodeResult.IsByDate)
            {
                return episodeResult.Year.HasValue && episodeResult.Month.HasValue && episodeResult.Day.HasValue
                    ? FormattableString.Invariant(
                        $"D{episodeResult.Year.Value}{episodeResult.Month.Value:D2}{episodeResult.Day.Value:D2}")
                    : null;
            }

            return episodeResult.SeasonNumber.HasValue && episodeResult.EpisodeNumber.HasValue
                ? FormattableString.Invariant($"S{episodeResult.SeasonNumber.Value}E{episodeResult.EpisodeNumber.Value}")
                : null;
        }
    }
}
