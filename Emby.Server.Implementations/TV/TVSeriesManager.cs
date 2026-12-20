#pragma warning disable CS1591

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq;
using Jellyfin.Data;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Extensions;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.TV;
using MediaBrowser.Model.Querying;
using Episode = MediaBrowser.Controller.Entities.TV.Episode;
using Series = MediaBrowser.Controller.Entities.TV.Series;

namespace Emby.Server.Implementations.TV
{
    public class TVSeriesManager : ITVSeriesManager
    {
        private readonly IUserDataManager _userDataManager;
        private readonly ILibraryManager _libraryManager;
        private readonly IServerConfigurationManager _configurationManager;

        public TVSeriesManager(IUserDataManager userDataManager, ILibraryManager libraryManager, IServerConfigurationManager configurationManager)
        {
            _userDataManager = userDataManager;
            _libraryManager = libraryManager;
            _configurationManager = configurationManager;
        }

        public QueryResult<BaseItem> GetNextUp(NextUpQuery query, DtoOptions options)
        {
            var user = query.User;

            var presentationUniqueKey = GetSeriesPresentationKey(query);

            if (!string.IsNullOrEmpty(presentationUniqueKey))
            {
                return GetNextUpBatched(query, user, [presentationUniqueKey], options);
            }

            var parents = GetNextUpParents(query, user);

            return GetNextUp(query, parents, options);
        }

        public QueryResult<BaseItem> GetNextUp(NextUpQuery request, BaseItem[] parentsFolders, DtoOptions options)
        {
            var user = request.User;

            string? presentationUniqueKey = null;
            int? limit = null;
            if (!request.SeriesId.IsNullOrEmpty())
            {
                if (_libraryManager.GetItemById(request.SeriesId.Value) is Series series)
                {
                    presentationUniqueKey = GetUniqueSeriesKey(series);
                    limit = 1;
                }
            }

            if (!string.IsNullOrEmpty(presentationUniqueKey))
            {
                return GetNextUpBatched(request, user, [presentationUniqueKey], options);
            }

            if (limit.HasValue)
            {
                limit = limit.Value + 10;
            }

            var nextUpSeriesKeys = _libraryManager.GetNextUpSeriesKeys(new InternalItemsQuery(user) { Limit = limit }, parentsFolders, request.NextUpDateCutoff);

            return GetNextUpBatched(request, user, nextUpSeriesKeys, options);
        }

        private string? GetSeriesPresentationKey(NextUpQuery query)
        {
            string? presentationUniqueKey = null;
            if (!query.SeriesId.IsNullOrEmpty())
            {
                if (_libraryManager.GetItemById(query.SeriesId.Value) is Series series)
                {
                    presentationUniqueKey = GetUniqueSeriesKey(series);
                }
            }

            return presentationUniqueKey;
        }

        private BaseItem[] GetNextUpParents(NextUpQuery query, User user)
        {
            BaseItem[] parents;

            if (query.ParentId.HasValue)
            {
                var parent = _libraryManager.GetItemById(query.ParentId.Value);

                if (parent is not null)
                {
                    parents = [parent];
                }
                else
                {
                    parents = [];
                }
            }
            else
            {
                parents = _libraryManager.GetUserRootFolder().GetChildren(user, true)
                   .Where(i => i is Folder)
                   .Where(i => !user.GetPreferenceValues<Guid>(PreferenceKind.LatestItemExcludes).Contains(i.Id))
                   .ToArray();
            }

            return parents;
        }

        private QueryResult<BaseItem> GetNextUpBatched(NextUpQuery request, User user, IReadOnlyList<string> seriesKeys, DtoOptions dtoOptions)
        {
            if (seriesKeys.Count == 0)
            {
                return new QueryResult<BaseItem>();
            }

            var includeSpecials = _configurationManager.Configuration.DisplaySpecialsWithinSeasons;
            var includeRewatching = request.EnableRewatching;

            var query = new InternalItemsQuery(user)
            {
                DtoOptions = dtoOptions
            };

            var batchResult = _libraryManager.GetNextUpEpisodesBatch(query, seriesKeys, includeSpecials, includeRewatching);

            var nextUpList = new List<(DateTime LastWatchedDate, Episode Episode)>();

            foreach (var seriesKey in seriesKeys)
            {
                if (!batchResult.TryGetValue(seriesKey, out var result))
                {
                    continue;
                }

                var nextEpisode = DetermineNextEpisode(new NextUpSubject(result, user), includeSpecials, request.EnableResumable, false);

                if (nextEpisode is not null)
                {
                    AddNextUpEntry(nextUpList, nextEpisode, result.LastWatched, user);
                }

                if (includeRewatching)
                {
                    AddRewatchingEntry(nextUpList, result, user, includeSpecials);
                }
            }

            var sortedEpisodes = nextUpList
                .OrderByDescending(x => x.LastWatchedDate)
                .Select(x => (BaseItem)x.Episode);

            return GetResult(sortedEpisodes, request);
        }

        private void AddRewatchingEntry(
            List<(DateTime LastWatchedDate, Episode Episode)> nextUpList,
            MediaBrowser.Controller.Persistence.NextUpEpisodeBatchResult result,
            User user,
            bool includeSpecials)
        {
            var nextPlayedEpisode = DetermineNextEpisodeForRewatching(result, user, includeSpecials);

            if (nextPlayedEpisode is not null)
            {
                AddNextUpEntry(nextUpList, nextPlayedEpisode, result.LastWatchedForRewatching, user);
            }
        }

        private void AddNextUpEntry(List<(DateTime LastWatchedDate, Episode Episode)> nextUpList, Episode nextEpisode, BaseItem? lastWatched, User user)
        {
            // The last played date and the version that was actually played live on the version item's user data
            // The played state propagated to the sibling versions carries no date
            var (playedVersion, lastPlayedDate) = GetMostRecentlyPlayedVersion(lastWatched, user);
            nextEpisode = GetPreferredVersion(nextEpisode, lastWatched, playedVersion);

            DateTime lastWatchedDate = DateTime.MinValue;
            if (lastWatched is not null)
            {
                lastWatchedDate = lastPlayedDate ?? DateTime.MinValue.AddDays(1);
            }

            nextUpList.Add((lastWatchedDate, nextEpisode));
        }

        private Episode? DetermineNextEpisode(
            NextUpSubject subject,
            bool includeSpecials,
            bool includeResumable,
            bool includePlayed)
        {
            var nextEpisode = (includePlayed ? subject.Result.NextPlayedForRewatching : subject.Result.NextUp) as Episode;
            var lastWatchedEpisode = (includePlayed ? subject.Result.LastWatchedForRewatching : subject.Result.LastWatched) as Episode;

            if (includeSpecials && subject.Result.Specials?.Count > 0)
            {
                var consideredEpisodes = GetConsideredEpisodes(subject.Result.Specials, lastWatchedEpisode, nextEpisode);

                if (consideredEpisodes.Count > 0)
                {
                    nextEpisode = GetNextEpisodeInAiredOrder(consideredEpisodes, subject.User, lastWatchedEpisode, includePlayed);
                }
            }

            if (IsSuppressedByResumeProgress(nextEpisode, subject.User, includeResumable))
            {
                return null;
            }

            return nextEpisode;
        }

        private bool IsSuppressedByResumeProgress([NotNullWhen(true)] Episode? nextEpisode, User user, bool includeResumable)
        {
            return nextEpisode is not null && !includeResumable && HasResumeProgress(nextEpisode, user);
        }

        private bool HasResumeProgress(Episode nextEpisode, User user)
        {
            // The resume progress may live on an alternate version
            foreach (var version in nextEpisode.GetAllVersions())
            {
                if (_userDataManager.GetUserData(user, version)?.PlaybackPositionTicks > 0)
                {
                    return true;
                }
            }

            return false;
        }

        private static List<Episode> GetConsideredEpisodes(
            IReadOnlyList<BaseItem> specials,
            Episode? lastWatchedEpisode,
            Episode? nextEpisode)
        {
            var consideredEpisodes = specials
                .Cast<Episode>()
                .Where(episode => episode.AirsBeforeSeasonNumber is not null || episode.AirsAfterSeasonNumber is not null)
                .ToList();

            if (lastWatchedEpisode is not null)
            {
                consideredEpisodes.Add(lastWatchedEpisode);
            }

            if (nextEpisode is not null)
            {
                consideredEpisodes.Add(nextEpisode);
            }

            return consideredEpisodes;
        }

        private Episode? GetNextEpisodeInAiredOrder(
            List<Episode> consideredEpisodes,
            User user,
            Episode? lastWatchedEpisode,
            bool includePlayed)
        {
            var sortedEpisodes = _libraryManager.Sort(consideredEpisodes, user, [(ItemSortBy.AiredEpisodeOrder, SortOrder.Ascending)])
                .Cast<Episode>();

            if (lastWatchedEpisode is not null)
            {
                sortedEpisodes = sortedEpisodes.SkipWhile(episode => !episode.Id.Equals(lastWatchedEpisode.Id)).Skip(1);
            }

            if (!includePlayed)
            {
                sortedEpisodes = sortedEpisodes.Where(episode => _userDataManager.GetUserData(user, episode) is not { Played: true });
            }

            return sortedEpisodes.FirstOrDefault();
        }

        private Episode? DetermineNextEpisodeForRewatching(
            MediaBrowser.Controller.Persistence.NextUpEpisodeBatchResult result,
            User user,
            bool includeSpecials)
        {
            return DetermineNextEpisode(new NextUpSubject(result, user), includeSpecials, includeResumable: false, includePlayed: true);
        }

        /// <summary>
        /// Gets the version of the last watched episode that was actually played, together with its last played date.
        /// The version that was played carries the most recent LastPlayedDate.
        /// dates.
        /// </summary>
        /// <param name="lastWatched">The last watched episode (any version).</param>
        /// <param name="user">The user.</param>
        /// <returns>The played version and its last played date.</returns>
        private (Video? PlayedVersion, DateTime? LastPlayedDate) GetMostRecentlyPlayedVersion(BaseItem? lastWatched, User user)
        {
            if (lastWatched is not Video lastWatchedVideo)
            {
                return (null, null);
            }

            var versions = lastWatchedVideo.GetAllVersions();
            var userDataByVersion = _userDataManager.GetUserDataBatch(versions, user);

            var playedVersion = VersionPlaybackSelector.SelectMostRecentlyPlayed(
                versions,
                version => userDataByVersion.GetValueOrDefault(version.Id),
                data => data.LastPlayedDate.HasValue);

            return (playedVersion, playedVersion is null ? null : userDataByVersion[playedVersion.Id].LastPlayedDate);
        }

        /// <summary>
        /// When the last watched episode was played as an alternate version, prefer the next episode's version with the matching name,
        /// so Next Up continues in the version the user has been watching instead of falling back to the primary.
        /// </summary>
        /// <param name="nextEpisode">The determined next episode (a primary).</param>
        /// <param name="lastWatched">The last watched episode.</param>
        /// <param name="playedVersion">The version of the last watched episode that was played.</param>
        /// <returns>The matching version of the next episode, or the episode itself.</returns>
        private Episode GetPreferredVersion(Episode nextEpisode, BaseItem? lastWatched, Video? playedVersion)
        {
            // No version preference, or the primary was played
            if (HasNoVersionPreference(lastWatched, playedVersion, out var lastWatchedVideo))
            {
                return nextEpisode;
            }

            // Match by version name
            var playedVersionId = playedVersion.Id.ToString("N", CultureInfo.InvariantCulture);
            var playedVersionName = lastWatchedVideo.GetMediaSources(false)
                .FirstOrDefault(source => string.Equals(source.Id, playedVersionId, StringComparison.OrdinalIgnoreCase))?.Name;

            if (string.IsNullOrEmpty(playedVersionName))
            {
                return nextEpisode;
            }

            var matchingSource = nextEpisode.GetMediaSources(false)
                .FirstOrDefault(source => string.Equals(source.Name, playedVersionName, StringComparison.OrdinalIgnoreCase));

            if (IsOtherVersionOf(nextEpisode, matchingSource, out var matchingId)
                && _libraryManager.GetItemById<Episode>(matchingId) is { } matchingVersion)
            {
                return matchingVersion;
            }

            return nextEpisode;
        }

        private static bool HasNoVersionPreference(
            BaseItem? lastWatched,
            [NotNullWhen(false)] Video? playedVersion,
            [NotNullWhen(false)] out Video? lastWatchedVideo)
        {
            lastWatchedVideo = lastWatched as Video;
            return lastWatchedVideo is null
                || playedVersion is null
                || !playedVersion.PrimaryVersionId.HasValue;
        }

        private static bool IsOtherVersionOf(Episode nextEpisode, MediaBrowser.Model.Dto.MediaSourceInfo? matchingSource, out Guid matchingId)
        {
            matchingId = default;
            return matchingSource is not null
                && Guid.TryParse(matchingSource.Id, out matchingId)
                && !matchingId.Equals(nextEpisode.Id);
        }

        private static string GetUniqueSeriesKey(Series series)
        {
            return series.GetPresentationUniqueKey();
        }

        private static QueryResult<BaseItem> GetResult(IEnumerable<BaseItem> items, NextUpQuery query)
        {
            int totalCount = 0;

            if (query.EnableTotalRecordCount)
            {
                var list = items.ToList();
                totalCount = list.Count;
                items = list;
            }

            if (query.StartIndex.HasValue)
            {
                items = items.Skip(query.StartIndex.Value);
            }

            if (query.Limit.HasValue && query.Limit.Value > 0)
            {
                items = items.Take(query.Limit.Value);
            }

            return new QueryResult<BaseItem>(
                query.StartIndex,
                totalCount,
                items.ToArray());
        }

        private readonly record struct NextUpSubject(MediaBrowser.Controller.Persistence.NextUpEpisodeBatchResult Result, User User);
    }
}
