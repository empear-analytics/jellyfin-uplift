#nullable disable

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data;
using Jellyfin.Data.Enums;
using Jellyfin.Data.Events;
using Jellyfin.Data.Queries;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Entities.Security;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Extensions;
using MediaBrowser.Common.Events;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Authentication;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Devices;
using MediaBrowser.Controller.Drawing;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Events;
using MediaBrowser.Controller.Events.Authentication;
using MediaBrowser.Controller.Events.Session;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Library;
using MediaBrowser.Model.Querying;
using MediaBrowser.Model.Session;
using MediaBrowser.Model.SyncPlay;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Episode = MediaBrowser.Controller.Entities.TV.Episode;

namespace Emby.Server.Implementations.Session
{
    public sealed partial class SessionManager : ISessionManager, IAsyncDisposable
    {
        private Task<MediaSourceInfo> GetMediaSource(BaseItem item, string mediaSourceId, string liveStreamId)
        {
            return _mediaSourceManager.GetMediaSource(item, mediaSourceId, liveStreamId, false, CancellationToken.None);
        }

        /// <summary>
        /// Updates the now playing item id.
        /// </summary>
        /// <returns>Task.</returns>
        private async Task UpdateNowPlayingItem(SessionInfo session, PlaybackProgressInfo info, BaseItem libraryItem, bool updateLastCheckInTime)
        {
            if (session is null)
            {
                return;
            }

            if (string.IsNullOrEmpty(info.MediaSourceId))
            {
                info.MediaSourceId = info.ItemId.ToString("N", CultureInfo.InvariantCulture);
            }

            if (IsItemInfoMissing(info, libraryItem))
            {
                var current = session.NowPlayingItem;

                if (current is null || !info.ItemId.Equals(current.Id))
                {
                    await SetNowPlayingItemInfoAsync(info, libraryItem).ConfigureAwait(false);
                }
                else
                {
                    info.Item = current;
                }
            }

            session.NowPlayingItem = info.Item;
            session.LastActivityDate = DateTime.UtcNow;

            if (updateLastCheckInTime)
            {
                session.LastPlaybackCheckIn = DateTime.UtcNow;
            }

            UpdateLastPausedDate(session, info);

            session.PlayState.IsPaused = info.IsPaused;
            session.PlayState.PositionTicks = info.PositionTicks;
            session.PlayState.MediaSourceId = info.MediaSourceId;
            session.PlayState.LiveStreamId = info.LiveStreamId;
            session.PlayState.CanSeek = info.CanSeek;
            session.PlayState.IsMuted = info.IsMuted;
            session.PlayState.VolumeLevel = info.VolumeLevel;
            session.PlayState.AudioStreamIndex = info.AudioStreamIndex;
            session.PlayState.SubtitleStreamIndex = info.SubtitleStreamIndex;
            session.PlayState.PlayMethod = info.PlayMethod;
            session.PlayState.RepeatMode = info.RepeatMode;
            session.PlayState.PlaybackOrder = info.PlaybackOrder;
            session.PlaylistItemId = info.PlaylistItemId;
        }

        private static bool IsItemInfoMissing(PlaybackProgressInfo info, BaseItem libraryItem)
        {
            return !info.ItemId.IsEmpty() && info.Item is null && libraryItem is not null;
        }

        private async Task SetNowPlayingItemInfoAsync(PlaybackProgressInfo info, BaseItem libraryItem)
        {
            var runtimeTicks = libraryItem.RunTimeTicks;

            MediaSourceInfo mediaSource = null;
            if (libraryItem is IHasMediaSources)
            {
                mediaSource = await GetMediaSource(libraryItem, info.MediaSourceId, info.LiveStreamId).ConfigureAwait(false);

                if (mediaSource is not null)
                {
                    runtimeTicks = mediaSource.RunTimeTicks;
                }
            }

            info.Item = GetItemInfo(libraryItem, mediaSource);

            info.Item.RunTimeTicks = runtimeTicks;
        }

        private static void UpdateLastPausedDate(SessionInfo session, PlaybackProgressInfo info)
        {
            if (info.IsPaused && session.LastPausedDate is null)
            {
                session.LastPausedDate = DateTime.UtcNow;
            }
            else if (!info.IsPaused)
            {
                session.LastPausedDate = null;
            }
        }

        /// <summary>
        /// Removes the now playing item id.
        /// </summary>
        /// <param name="session">The session.</param>
        private void RemoveNowPlayingItem(SessionInfo session)
        {
            session.NowPlayingItem = null;
            session.FullNowPlayingItem = null;
            session.PlayState = new PlayerStateInfo();

            if (!string.IsNullOrEmpty(session.DeviceId))
            {
                ClearTranscodingInfo(session.DeviceId);
            }
        }

        private void StartCheckTimers()
        {
            _idleTimer ??= new Timer(CheckForIdlePlayback, null, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5));

            if (_config.Configuration.InactiveSessionThreshold > 0)
            {
                _inactiveTimer ??= new Timer(CheckForInactiveSteams, null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
            }
            else
            {
                StopInactiveCheckTimer();
            }
        }

        private void StopIdleCheckTimer()
        {
            if (_idleTimer is not null)
            {
                _idleTimer.Dispose();
                _idleTimer = null;
            }
        }

        private void StopInactiveCheckTimer()
        {
            if (_inactiveTimer is not null)
            {
                _inactiveTimer.Dispose();
                _inactiveTimer = null;
            }
        }

        private async void CheckForIdlePlayback(object state)
        {
            var playingSessions = Sessions.Where(i => i.NowPlayingItem is not null)
                .ToList();

            if (playingSessions.Count > 0)
            {
                var idle = playingSessions
                    .Where(i => (DateTime.UtcNow - i.LastPlaybackCheckIn).TotalMinutes > 5);

                foreach (var session in idle)
                {
                    _logger.LogDebug("Session {0} has gone idle while playing", session.Id);

                    try
                    {
                        await OnPlaybackStopped(new PlaybackStopInfo
                        {
                            Item = session.NowPlayingItem,
                            ItemId = session.NowPlayingItem is null ? Guid.Empty : session.NowPlayingItem.Id,
                            SessionId = session.Id,
                            MediaSourceId = session.PlayState?.MediaSourceId,
                            PositionTicks = session.LastPlaybackCheckInPositionTicks
                        }).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogDebug(ex, "Error calling OnPlaybackStopped");
                    }
                }
            }
            else
            {
                StopIdleCheckTimer();
            }
        }

        private async void CheckForInactiveSteams(object state)
        {
            var inactiveSessions = Sessions.Where(i =>
                    i.NowPlayingItem is not null
                    && i.PlayState.IsPaused
                    && (DateTime.UtcNow - i.LastPausedDate).Value.TotalMinutes > _config.Configuration.InactiveSessionThreshold);

            foreach (var session in inactiveSessions)
            {
                _logger.LogDebug("Session {Session} has been inactive for {InactiveTime} minutes. Stopping it.", session.Id, _config.Configuration.InactiveSessionThreshold);

                try
                {
                    await SendPlaystateCommand(
                        session.Id,
                        session.Id,
                        new PlaystateRequest()
                        {
                            Command = PlaystateCommand.Stop,
                            ControllingUserId = session.UserId.ToString(),
                            SeekPositionTicks = session.PlayState?.PositionTicks
                        },
                        CancellationToken.None).ConfigureAwait(true);
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Error calling SendPlaystateCommand for stopping inactive session {Session}.", session.Id);
                }
            }

            bool playingSessions = Sessions.Any(i => i.NowPlayingItem is not null);

            if (!playingSessions)
            {
                StopInactiveCheckTimer();
            }
        }

        private BaseItem GetNowPlayingItem(SessionInfo session, Guid itemId)
        {
            if (session is null)
            {
                return null;
            }

            var item = session.FullNowPlayingItem;
            if (item is not null && item.Id.Equals(itemId))
            {
                return item;
            }

            item = _libraryManager.GetItemById(itemId);

            session.FullNowPlayingItem = item;

            return item;
        }

        /// <summary>
        /// Resolves the item whose user data (playback position, played status) should be updated
        /// for a playback report. When an alternate version is played the client reports the displayed
        /// item as <c>ItemId</c> and the played version as <c>MediaSourceId</c>.
        /// </summary>
        /// <param name="libraryItem">The now playing (displayed) item.</param>
        /// <param name="mediaSourceId">The reported media source id.</param>
        /// <returns>The item to track progress against.</returns>
        private BaseItem GetProgressItem(BaseItem libraryItem, string mediaSourceId)
        {
            if (IsAlternateVersionSource(libraryItem, mediaSourceId, out var libraryVideo, out var mediaSourceItemId))
            {
                var versionItem = libraryVideo.GetAlternateVersion(mediaSourceItemId);
                if (versionItem is not null)
                {
                    return versionItem;
                }
            }

            return libraryItem;
        }

        private static bool IsAlternateVersionSource(BaseItem libraryItem, string mediaSourceId, out Video libraryVideo, out Guid mediaSourceItemId)
        {
            libraryVideo = libraryItem as Video;
            mediaSourceItemId = default;
            return libraryVideo is not null
                && !string.IsNullOrEmpty(mediaSourceId)
                && Guid.TryParse(mediaSourceId, out mediaSourceItemId)
                && !mediaSourceItemId.Equals(libraryVideo.Id);
        }

        /// <summary>
        /// Used to report that playback has started for an item.
        /// </summary>
        /// <param name="info">The info.</param>
        /// <returns>Task.</returns>
        /// <exception cref="ArgumentNullException"><c>info</c> is <c>null</c>.</exception>
        public async Task OnPlaybackStart(PlaybackStartInfo info)
        {
            CheckDisposed();

            ArgumentNullException.ThrowIfNull(info);

            var session = GetSession(info.SessionId);

            var libraryItem = info.ItemId.IsEmpty()
                ? null
                : GetNowPlayingItem(session, info.ItemId);

            await UpdateNowPlayingItem(session, info, libraryItem, true).ConfigureAwait(false);

            if (!string.IsNullOrEmpty(session.DeviceId) && info.PlayMethod != PlayMethod.Transcode)
            {
                ClearTranscodingInfo(session.DeviceId);
            }

            session.StartAutomaticProgress(info);

            var users = GetUsers(session);

            if (libraryItem is not null)
            {
                var progressItem = GetProgressItem(libraryItem, info.MediaSourceId);
                foreach (var user in users)
                {
                    OnPlaybackStart(user, progressItem);
                }
            }

            if (!string.IsNullOrEmpty(info.LiveStreamId))
            {
                UpdateLiveStreamActiveSessionMappings(info.LiveStreamId, info.SessionId, info.PlaySessionId);
            }

            var eventArgs = new PlaybackStartEventArgs
            {
                Item = libraryItem,
                Users = users,
                MediaSourceId = info.MediaSourceId,
                MediaInfo = info.Item,
                DeviceName = session.DeviceName,
                ClientName = session.Client,
                DeviceId = session.DeviceId,
                Session = session,
                PlaybackPositionTicks = info.PositionTicks,
                PlaySessionId = info.PlaySessionId
            };

            if (info.Item is not null)
            {
                _logger.LogInformation(
                    "User {0} started playback of '{1}' ({2} {3})",
                    session.UserName,
                    info.Item.Name,
                    session.Client,
                    session.ApplicationVersion);
            }

            await _eventManager.PublishAsync(eventArgs).ConfigureAwait(false);

            // Nothing to save here
            // Fire events to inform plugins
            EventHelper.QueueEventIfNotNull(
                PlaybackStart,
                this,
                eventArgs,
                _logger);

            StartCheckTimers();
        }

        /// <summary>
        /// Called when [playback start].
        /// </summary>
        /// <param name="user">The user object.</param>
        /// <param name="item">The item.</param>
        private void OnPlaybackStart(User user, BaseItem item)
        {
            var data = _userDataManager.GetUserData(user, item);

            data.PlayCount++;

            // Re-watching a played item only counts once a progress or stop report gets past the resume threshold,
            // otherwise rewatch Next Up moves on from an episode that was barely started
            if (!data.Played || !item.SupportsPositionTicksResume)
            {
                data.LastPlayedDate = DateTime.UtcNow;
            }

            if (item.SupportsPlayedStatus && !item.SupportsPositionTicksResume)
            {
                data.Played = true;
            }

            _userDataManager.SaveUserData(user, item, data, UserDataSaveReason.PlaybackStart, CancellationToken.None);
        }

        /// <inheritdoc />
        public Task OnPlaybackProgress(PlaybackProgressInfo info)
        {
            return OnPlaybackProgress(info, false);
        }

        private void UpdateLiveStreamActiveSessionMappings(string liveStreamId, string sessionId, string playSessionId)
        {
            var activeSessionMappings = _activeLiveStreamSessions.GetOrAdd(liveStreamId, _ => new ConcurrentDictionary<string, string>());

            if (!string.IsNullOrEmpty(playSessionId))
            {
                MapPlaySession(activeSessionMappings, new PlaySessionMapping(sessionId, playSessionId));
            }
            else
            {
                MapSessionWithoutPlaySession(activeSessionMappings, sessionId);
            }
        }

        private static void MapPlaySession(ConcurrentDictionary<string, string> activeSessionMappings, PlaySessionMapping mapping)
        {
            if (!activeSessionMappings.TryGetValue(mapping.SessionId, out var currentPlaySessionId) || currentPlaySessionId != mapping.PlaySessionId)
            {
                if (!string.IsNullOrEmpty(currentPlaySessionId))
                {
                    activeSessionMappings.TryRemove(currentPlaySessionId, out _);
                }

                activeSessionMappings[mapping.SessionId] = mapping.PlaySessionId;
                activeSessionMappings[mapping.PlaySessionId] = mapping.SessionId;
            }
        }

        private static void MapSessionWithoutPlaySession(ConcurrentDictionary<string, string> activeSessionMappings, string sessionId)
        {
            if (!activeSessionMappings.TryGetValue(sessionId, out _))
            {
                activeSessionMappings[sessionId] = string.Empty;
            }
        }

        /// <summary>
        /// Used to report playback progress for an item.
        /// </summary>
        /// <param name="info">The playback progress info.</param>
        /// <param name="isAutomated">Whether this is an automated update.</param>
        /// <returns>Task.</returns>
        public async Task OnPlaybackProgress(PlaybackProgressInfo info, bool isAutomated)
        {
            CheckDisposed();

            ArgumentNullException.ThrowIfNull(info);

            var session = GetSession(info.SessionId, false);
            if (session is null)
            {
                return;
            }

            var libraryItem = info.ItemId.IsEmpty()
                ? null
                : GetNowPlayingItem(session, info.ItemId);

            await UpdateNowPlayingItem(session, info, libraryItem, !isAutomated).ConfigureAwait(false);

            if (!string.IsNullOrEmpty(session.DeviceId) && info.PlayMethod != PlayMethod.Transcode)
            {
                ClearTranscodingInfo(session.DeviceId);
            }

            var users = GetUsers(session);

            SaveProgressUserData(users, libraryItem, info, isAutomated);

            if (!string.IsNullOrEmpty(info.LiveStreamId))
            {
                UpdateLiveStreamActiveSessionMappings(info.LiveStreamId, info.SessionId, info.PlaySessionId);
            }

            var eventArgs = new PlaybackProgressEventArgs
            {
                Item = libraryItem,
                Users = users,
                PlaybackPositionTicks = session.PlayState.PositionTicks,
                MediaSourceId = session.PlayState.MediaSourceId,
                MediaInfo = info.Item,
                DeviceName = session.DeviceName,
                ClientName = session.Client,
                DeviceId = session.DeviceId,
                IsPaused = info.IsPaused,
                PlaySessionId = info.PlaySessionId,
                IsAutomated = isAutomated,
                Session = session
            };

            await _eventManager.PublishAsync(eventArgs).ConfigureAwait(false);

            PlaybackProgress?.Invoke(this, eventArgs);

            if (!isAutomated)
            {
                session.StartAutomaticProgress(info);
            }

            StartCheckTimers();
        }

        private void SaveProgressUserData(List<User> users, BaseItem libraryItem, PlaybackProgressInfo info, bool isAutomated)
        {
            // only update saved user data on actual check-ins, not automated ones
            if (libraryItem is not null && !isAutomated)
            {
                var progressItem = GetProgressItem(libraryItem, info.MediaSourceId);
                foreach (var user in users)
                {
                    OnPlaybackProgress(user, progressItem, info);
                }
            }
        }

        private void OnPlaybackProgress(User user, BaseItem item, PlaybackProgressInfo info)
        {
            var data = _userDataManager.GetUserData(user, item);

            var positionTicks = info.PositionTicks;

            var changed = false;

            changed = UpdateProgressPosition(item, data, positionTicks, changed);

            var tracksChanged = UpdatePlaybackSettings(user, info, data);
            if (tracksChanged)
            {
                changed = true;
            }

            SaveProgressIfChanged(user, item, data, changed);

            if (HasUnrememberedStreamSelection(user, info))
            {
                _userDataManager.ResetPlaybackStreamSelections(user, item);
            }
        }

        private static bool HasUnrememberedStreamSelection(User user, PlaybackProgressInfo info)
        {
            return (!user.RememberAudioSelections && info.AudioStreamIndex.HasValue)
                || (!user.RememberSubtitleSelections && info.SubtitleStreamIndex.HasValue);
        }

        private bool UpdateProgressPosition(BaseItem item, UserItemData data, long? positionTicks, bool changed)
        {
            if (positionTicks.HasValue)
            {
                var playedToCompletion = _userDataManager.UpdatePlayState(item, data, positionTicks.Value);
                if (playedToCompletion || data.PlaybackPositionTicks > 0)
                {
                    data.LastPlayedDate = DateTime.UtcNow;
                }

                changed = true;
            }

            return changed;
        }

        private void SaveProgressIfChanged(User user, BaseItem item, UserItemData data, bool changed)
        {
            if (changed)
            {
                _userDataManager.SaveUserData(user, item, data, UserDataSaveReason.PlaybackProgress, CancellationToken.None);

                // A completed version marks every alternate version played and clears their resume points, so the
                // whole movie leaves Continue Watching and reads as watched everywhere. (Per-version resume positions
                // only persist while nothing has been completed yet.)
                if (data.Played == true && item is Video playedVideo)
                {
                    playedVideo.PropagatePlayedState(user, true);
                }
            }
        }

        private static bool UpdatePlaybackSettings(User user, PlaybackProgressInfo info, UserItemData data)
        {
            var changed = false;

            if (user.RememberAudioSelections)
            {
                changed = RememberAudioStreamIndex(info, data, changed);
            }
            else
            {
                changed = ClearAudioStreamIndex(data, changed);
            }

            if (user.RememberSubtitleSelections)
            {
                changed = RememberSubtitleStreamIndex(info, data, changed);
            }
            else
            {
                changed = ClearSubtitleStreamIndex(data, changed);
            }

            return changed;
        }

        private static bool RememberAudioStreamIndex(PlaybackProgressInfo info, UserItemData data, bool changed)
        {
            if (info.AudioStreamIndex.HasValue && data.AudioStreamIndex != info.AudioStreamIndex)
            {
                data.AudioStreamIndex = info.AudioStreamIndex;
                changed = true;
            }

            return changed;
        }

        private static bool ClearAudioStreamIndex(UserItemData data, bool changed)
        {
            if (data.AudioStreamIndex.HasValue)
            {
                data.AudioStreamIndex = null;
                changed = true;
            }

            return changed;
        }

        private static bool RememberSubtitleStreamIndex(PlaybackProgressInfo info, UserItemData data, bool changed)
        {
            if (info.SubtitleStreamIndex.HasValue && data.SubtitleStreamIndex != info.SubtitleStreamIndex)
            {
                data.SubtitleStreamIndex = info.SubtitleStreamIndex;
                changed = true;
            }

            return changed;
        }

        private static bool ClearSubtitleStreamIndex(UserItemData data, bool changed)
        {
            if (data.SubtitleStreamIndex.HasValue)
            {
                data.SubtitleStreamIndex = null;
                changed = true;
            }

            return changed;
        }

        /// <summary>
        /// Used to report that playback has ended for an item.
        /// </summary>
        /// <param name="info">The info.</param>
        /// <returns>Task.</returns>
        /// <exception cref="ArgumentNullException"><c>info</c> is <c>null</c>.</exception>
        /// <exception cref="ArgumentOutOfRangeException"><c>info.PositionTicks</c> is <c>null</c> or negative.</exception>
        public async Task OnPlaybackStopped(PlaybackStopInfo info)
        {
            CheckDisposed();

            ArgumentNullException.ThrowIfNull(info);

            var session = GetSession(info.SessionId);

            session.StopAutomaticProgress();

            await ThrowIfNegativePositionAsync(session, info).ConfigureAwait(false);

            var libraryItem = info.ItemId.IsEmpty()
                ? null
                : GetNowPlayingItem(session, info.ItemId);

            await ResolveStoppedItemAsync(session, info, libraryItem).ConfigureAwait(false);

            LogPlaybackStopped(session, info);

            if (info.NowPlayingQueue is not null)
            {
                session.NowPlayingQueue = info.NowPlayingQueue;
            }

            session.PlaylistItemId = info.PlaylistItemId;

            RemoveNowPlayingItem(session);

            var users = GetUsers(session);
            var playedToCompletion = SaveStoppedUserData(users, libraryItem, info);

            if (!string.IsNullOrEmpty(info.LiveStreamId))
            {
                await CloseLiveStreamIfNeededAsync(info.LiveStreamId, session.Id).ConfigureAwait(false);
            }

            var eventArgs = new PlaybackStopEventArgs
            {
                Item = libraryItem,
                Users = users,
                PlaybackPositionTicks = info.PositionTicks,
                PlayedToCompletion = playedToCompletion,
                MediaSourceId = info.MediaSourceId,
                MediaInfo = info.Item,
                DeviceName = session.DeviceName,
                ClientName = session.Client,
                DeviceId = session.DeviceId,
                Session = session,
                PlaySessionId = info.PlaySessionId
            };

            await _eventManager.PublishAsync(eventArgs).ConfigureAwait(false);

            EventHelper.QueueEventIfNotNull(PlaybackStopped, this, eventArgs, _logger);
        }

        private async Task ThrowIfNegativePositionAsync(SessionInfo session, PlaybackStopInfo info)
        {
            if (info.PositionTicks.HasValue && info.PositionTicks.Value < 0)
            {
                // Ensure live stream is cleaned up before throwing, to prevent tuner
                // resource leaks when stalled clients report a negative PositionTicks.
                if (!string.IsNullOrEmpty(info.LiveStreamId))
                {
                    await CloseLiveStreamIfNeededAsync(info.LiveStreamId, session.Id).ConfigureAwait(false);
                }

                throw new ArgumentOutOfRangeException(nameof(info), "The PlaybackStopInfo's PositionTicks was negative.");
            }
        }

        private async Task ResolveStoppedItemAsync(SessionInfo session, PlaybackStopInfo info, BaseItem libraryItem)
        {
            // Normalize
            if (string.IsNullOrEmpty(info.MediaSourceId))
            {
                info.MediaSourceId = info.ItemId.ToString("N", CultureInfo.InvariantCulture);
            }

            if (IsStoppedItemInfoMissing(info, libraryItem))
            {
                var current = session.NowPlayingItem;

                if (current is null || !info.ItemId.Equals(current.Id))
                {
                    MediaSourceInfo mediaSource = null;

                    if (libraryItem is IHasMediaSources)
                    {
                        mediaSource = await GetMediaSource(libraryItem, info.MediaSourceId, info.LiveStreamId).ConfigureAwait(false);
                    }

                    info.Item = GetItemInfo(libraryItem, mediaSource);
                }
                else
                {
                    info.Item = current;
                }
            }
        }

        private static bool IsStoppedItemInfoMissing(PlaybackStopInfo info, BaseItem libraryItem)
        {
            return !info.ItemId.IsEmpty() && info.Item is null && libraryItem is not null;
        }

        private void LogPlaybackStopped(SessionInfo session, PlaybackStopInfo info)
        {
            if (info.Item is not null)
            {
                var msString = info.PositionTicks.HasValue ? (info.PositionTicks.Value / 10000).ToString(CultureInfo.InvariantCulture) : "unknown";

                _logger.LogInformation(
                    "User {0} stopped playback of '{1}' at {2}ms ({3} {4})",
                    session.UserName,
                    info.Item.Name,
                    msString,
                    session.Client,
                    session.ApplicationVersion);
            }
        }

        private bool SaveStoppedUserData(List<User> users, BaseItem libraryItem, PlaybackStopInfo info)
        {
            var playedToCompletion = false;

            if (libraryItem is not null)
            {
                var progressItem = GetProgressItem(libraryItem, info.MediaSourceId);
                foreach (var user in users)
                {
                    playedToCompletion = OnPlaybackStopped(user, progressItem, info.PositionTicks, info.Failed);
                }
            }

            return playedToCompletion;
        }

        private bool OnPlaybackStopped(User user, BaseItem item, long? positionTicks, bool playbackFailed)
        {
            if (playbackFailed)
            {
                return false;
            }

            var data = _userDataManager.GetUserData(user, item);
            bool playedToCompletion;
            if (positionTicks.HasValue)
            {
                playedToCompletion = _userDataManager.UpdatePlayState(item, data, positionTicks.Value);
                if (playedToCompletion || data.PlaybackPositionTicks > 0)
                {
                    data.LastPlayedDate = DateTime.UtcNow;
                }
            }
            else
            {
                // If the client isn't able to report this, then we'll just have to make an assumption
                data.PlayCount++;
                data.Played = item.SupportsPlayedStatus;
                data.PlaybackPositionTicks = 0;
                data.LastPlayedDate = DateTime.UtcNow;
                playedToCompletion = true;
            }

            _userDataManager.SaveUserData(user, item, data, UserDataSaveReason.PlaybackFinished, CancellationToken.None);

            // A completed version marks every alternate version played and clears their resume points, so the
            // whole movie leaves Continue Watching and reads as watched everywhere. (Per-version resume positions
            // only persist while nothing has been completed yet.)
            if (data.Played == true && item is Video playedVideo)
            {
                playedVideo.PropagatePlayedState(user, true);
            }

            return playedToCompletion;
        }

        private readonly record struct PlaySessionMapping(string SessionId, string PlaySessionId);
    }
}
