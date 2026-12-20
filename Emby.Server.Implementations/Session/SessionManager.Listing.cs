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
        /// <inheritdoc />
        public SessionInfoDto ToSessionInfoDto(SessionInfo sessionInfo)
        {
            return new SessionInfoDto
            {
                PlayState = sessionInfo.PlayState,
                AdditionalUsers = sessionInfo.AdditionalUsers,
                Capabilities = _deviceManager.ToClientCapabilitiesDto(sessionInfo.Capabilities),
                RemoteEndPoint = sessionInfo.RemoteEndPoint,
                PlayableMediaTypes = sessionInfo.PlayableMediaTypes,
                Id = sessionInfo.Id,
                UserId = sessionInfo.UserId,
                UserName = sessionInfo.UserName,
                Client = sessionInfo.Client,
                LastActivityDate = sessionInfo.LastActivityDate,
                LastPlaybackCheckIn = sessionInfo.LastPlaybackCheckIn,
                LastPausedDate = sessionInfo.LastPausedDate,
                DeviceName = sessionInfo.DeviceName,
                DeviceType = sessionInfo.DeviceType,
                NowPlayingItem = sessionInfo.NowPlayingItem,
                NowViewingItem = sessionInfo.NowViewingItem,
                DeviceId = sessionInfo.DeviceId,
                ApplicationVersion = sessionInfo.ApplicationVersion,
                TranscodingInfo = sessionInfo.TranscodingInfo,
                IsActive = sessionInfo.IsActive,
                SupportsMediaControl = sessionInfo.SupportsMediaControl,
                SupportsRemoteControl = sessionInfo.SupportsRemoteControl,
                NowPlayingQueue = sessionInfo.NowPlayingQueue,
                HasCustomDeviceName = sessionInfo.HasCustomDeviceName,
                PlaylistItemId = sessionInfo.PlaylistItemId,
                ServerId = sessionInfo.ServerId,
                UserPrimaryImageTag = sessionInfo.UserPrimaryImageTag,
                SupportedCommands = sessionInfo.SupportedCommands
            };
        }

        /// <summary>
        /// Reports the capabilities.
        /// </summary>
        /// <param name="controllingSessionId">The controlling session identifier.</param>
        /// <param name="sessionId">The session identifier.</param>
        /// <param name="capabilities">The capabilities.</param>
        /// <exception cref="SecurityException">The controlling user is not allowed to control the session.</exception>
        public void ReportCapabilities(string controllingSessionId, string sessionId, ClientCapabilities capabilities)
        {
            CheckDisposed();

            var session = GetSession(sessionId);

            if (!string.IsNullOrEmpty(controllingSessionId))
            {
                AssertCanControl(session, GetSession(controllingSessionId));
            }

            ReportCapabilities(session, capabilities, true);
        }

        private void ReportCapabilities(
            SessionInfo session,
            ClientCapabilities capabilities,
            bool saveCapabilities)
        {
            session.Capabilities = capabilities;

            if (saveCapabilities)
            {
                CapabilitiesChanged?.Invoke(
                    this,
                    new SessionEventArgs
                    {
                        SessionInfo = session
                    });

                _deviceManager.SaveCapabilities(session.DeviceId, capabilities);
            }
        }

        /// <summary>
        /// Converts a BaseItem to a BaseItemInfo.
        /// </summary>
        private BaseItemDto GetItemInfo(BaseItem item, MediaSourceInfo mediaSource)
        {
            ArgumentNullException.ThrowIfNull(item);

            var dtoOptions = _itemInfoDtoOptions;

            if (_itemInfoDtoOptions is null)
            {
                dtoOptions = new DtoOptions
                {
                    AddProgramRecordingInfo = false
                };

                var fields = dtoOptions.Fields.ToList();

                fields.Remove(ItemFields.CanDelete);
                fields.Remove(ItemFields.CanDownload);
                fields.Remove(ItemFields.ChildCount);
                fields.Remove(ItemFields.CustomRating);
                fields.Remove(ItemFields.DateLastMediaAdded);
                fields.Remove(ItemFields.DateLastRefreshed);
                fields.Remove(ItemFields.DateLastSaved);
                fields.Remove(ItemFields.DisplayPreferencesId);
                fields.Remove(ItemFields.Etag);
                fields.Remove(ItemFields.ItemCounts);
                fields.Remove(ItemFields.MediaSourceCount);
                fields.Remove(ItemFields.MediaStreams);
                fields.Remove(ItemFields.MediaSources);
                fields.Remove(ItemFields.People);
                fields.Remove(ItemFields.PlayAccess);
                fields.Remove(ItemFields.People);
                fields.Remove(ItemFields.ProductionLocations);
                fields.Remove(ItemFields.RecursiveItemCount);
                fields.Remove(ItemFields.RemoteTrailers);
                fields.Remove(ItemFields.SeasonUserData);
                fields.Remove(ItemFields.Settings);
                fields.Remove(ItemFields.SortName);
                fields.Remove(ItemFields.Tags);

                dtoOptions.Fields = fields.ToArray();

                _itemInfoDtoOptions = dtoOptions;
            }

            var info = _dtoService.GetBaseItemDto(item, dtoOptions);

            if (mediaSource is not null)
            {
                info.MediaStreams = mediaSource.MediaStreams.ToArray();
            }

            return info;
        }

        private string GetImageCacheTag(User user)
        {
            try
            {
                return _imageProcessor.GetImageCacheTag(user);
            }
            catch (Exception e)
            {
                _logger.LogError(e, "Error getting image information for profile image");
                return null;
            }
        }

        /// <inheritdoc />
        public void ReportNowViewingItem(string controllingSessionId, string sessionId, string itemId)
        {
            ArgumentException.ThrowIfNullOrEmpty(itemId);

            var item = _libraryManager.GetItemById(new Guid(itemId));
            var session = GetSession(sessionId);

            if (!string.IsNullOrEmpty(controllingSessionId))
            {
                AssertCanControl(session, GetSession(controllingSessionId));
            }

            session.NowViewingItem = GetItemInfo(item, null);
        }

        /// <inheritdoc />
        public void ReportTranscodingInfo(string deviceId, TranscodingInfo info)
        {
            var session = Sessions.FirstOrDefault(i =>
                string.Equals(i.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase));

            if (session is not null)
            {
                session.TranscodingInfo = info;
            }
        }

        /// <inheritdoc />
        public void ClearTranscodingInfo(string deviceId)
        {
            ReportTranscodingInfo(deviceId, null);
        }

        /// <inheritdoc/>
        public IReadOnlyList<SessionInfoDto> GetSessions(
            Guid userId,
            string deviceId,
            int? activeWithinSeconds,
            Guid? controllableUserToCheck,
            bool isApiKey)
        {
            var result = FilterByDeviceId(Sessions, deviceId);

            var userCanControlOthers = false;
            var userIsAdmin = false;
            User user = null;

            if (isApiKey)
            {
                userCanControlOthers = true;
                userIsAdmin = true;
            }
            else if (!userId.IsEmpty())
            {
                user = _userManager.GetUserById(userId);
                if (user is not null)
                {
                    userCanControlOthers = user.HasPermission(PermissionKind.EnableRemoteControlOfOtherUsers);
                    userIsAdmin = user.HasPermission(PermissionKind.IsAdministrator);
                }
                else
                {
                    return [];
                }
            }

            if (!controllableUserToCheck.IsNullOrEmpty())
            {
                result = result.Where(i => i.SupportsRemoteControl);

                var controlledUser = _userManager.GetUserById(controllableUserToCheck.Value);
                if (controlledUser is null)
                {
                    return [];
                }

                result = FilterByControlPermissions(result, controlledUser, userCanControlOthers, userId);

                result = FilterByDeviceAccess(result, isApiKey, user);
            }
            else if (!userIsAdmin)
            {
                // Request isn't from administrator, limit to "own" sessions.
                result = result.Where(i => i.UserId.IsEmpty() || i.ContainsUser(userId));
            }

            result = HideAccelerationTypeFromNonAdmin(result, userIsAdmin);

            result = FilterActiveWithin(result, activeWithinSeconds);

            return result.Select(ToSessionInfoDto).ToList();
        }

        private static IEnumerable<SessionInfo> FilterByDeviceId(IEnumerable<SessionInfo> result, string deviceId)
        {
            if (!string.IsNullOrEmpty(deviceId))
            {
                result = result.Where(i => string.Equals(i.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase));
            }

            return result;
        }

        private static IEnumerable<SessionInfo> FilterByControlPermissions(IEnumerable<SessionInfo> result, User controlledUser, bool userCanControlOthers, Guid userId)
        {
            if (!controlledUser.HasPermission(PermissionKind.EnableSharedDeviceControl))
            {
                // Controlled user has device sharing disabled
                result = result.Where(i => !i.UserId.IsEmpty());
            }

            if (!userCanControlOthers)
            {
                // User cannot control other user's sessions, validate user id.
                result = result.Where(i => i.UserId.IsEmpty() || i.ContainsUser(userId));
            }

            return result;
        }

        private IEnumerable<SessionInfo> FilterByDeviceAccess(IEnumerable<SessionInfo> result, bool isApiKey, User user)
        {
            result = result.Where(i =>
            {
                if (isApiKey)
                {
                    return true;
                }

                if (user is null)
                {
                    return false;
                }

                return string.IsNullOrWhiteSpace(i.DeviceId) || _deviceManager.CanAccessDevice(user, i.DeviceId);
            });
            return result;
        }

        private static IEnumerable<SessionInfo> HideAccelerationTypeFromNonAdmin(IEnumerable<SessionInfo> result, bool userIsAdmin)
        {
            if (!userIsAdmin)
            {
                // Don't report acceleration type for non-admin users.
                result = result.Select(r =>
                {
                    if (r.TranscodingInfo is not null)
                    {
                        r.TranscodingInfo.HardwareAccelerationType = HardwareAccelerationType.none;
                    }

                    return r;
                });
            }

            return result;
        }

        private static IEnumerable<SessionInfo> FilterActiveWithin(IEnumerable<SessionInfo> result, int? activeWithinSeconds)
        {
            if (activeWithinSeconds.HasValue && activeWithinSeconds.Value > 0)
            {
                var minActiveDate = DateTime.UtcNow.AddSeconds(0 - activeWithinSeconds.Value);
                result = result.Where(i => i.LastActivityDate >= minActiveDate);
            }

            return result;
        }

        /// <inheritdoc />
        public Task SendMessageToAdminSessions<T>(SessionMessageType name, T data, CancellationToken cancellationToken)
        {
            CheckDisposed();

            var adminUserIds = _userManager.GetUsers()
                .Where(i => i.HasPermission(PermissionKind.IsAdministrator))
                .Select(i => i.Id)
                .ToList();

            return SendMessageToUserSessions(adminUserIds, name, data, cancellationToken);
        }

        /// <inheritdoc />
        public Task SendMessageToUserSessions<T>(List<Guid> userIds, SessionMessageType name, Func<T> dataFn, CancellationToken cancellationToken)
        {
            CheckDisposed();

            var sessions = Sessions.Where(i => userIds.Any(i.ContainsUser)).ToList();

            if (sessions.Count == 0)
            {
                return Task.CompletedTask;
            }

            return SendMessageToSessions(sessions, name, dataFn(), cancellationToken);
        }

        /// <inheritdoc />
        public Task SendMessageToUserSessions<T>(List<Guid> userIds, SessionMessageType name, T data, CancellationToken cancellationToken)
        {
            CheckDisposed();

            var sessions = Sessions.Where(i => userIds.Any(i.ContainsUser));
            return SendMessageToSessions(sessions, name, data, cancellationToken);
        }

        /// <inheritdoc />
        public Task SendMessageToUserDeviceSessions<T>(string deviceId, SessionMessageType name, T data, CancellationToken cancellationToken)
        {
            CheckDisposed();

            var sessions = Sessions.Where(i => string.Equals(i.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase));

            return SendMessageToSessions(sessions, name, data, cancellationToken);
        }

        /// <summary>
        /// Logs the user activity.
        /// </summary>
        /// <param name="appName">Type of the client.</param>
        /// <param name="appVersion">The app version.</param>
        /// <param name="deviceId">The device id.</param>
        /// <param name="deviceName">Name of the device.</param>
        /// <param name="remoteEndPoint">The remote end point.</param>
        /// <param name="user">The user.</param>
        /// <returns>SessionInfo.</returns>
        public async Task<SessionInfo> LogSessionActivity(
            string appName,
            string appVersion,
            string deviceId,
            string deviceName,
            string remoteEndPoint,
            User user)
        {
            CheckDisposed();

            ArgumentException.ThrowIfNullOrEmpty(appName);
            ArgumentException.ThrowIfNullOrEmpty(appVersion);
            ArgumentException.ThrowIfNullOrEmpty(deviceId);

            var activityDate = DateTime.UtcNow;
            var session = GetSessionInfo(new SessionClient(appName, appVersion, deviceId, deviceName, remoteEndPoint), user);
            var lastActivityDate = session.LastActivityDate;
            session.LastActivityDate = activityDate;

            if (user is not null)
            {
                var userLastActivityDate = user.LastActivityDate ?? DateTime.MinValue;

                if ((activityDate - userLastActivityDate).TotalSeconds > 60)
                {
                    try
                    {
                        user.LastActivityDate = activityDate;
                        await _userManager.UpdateUserAsync(user).ConfigureAwait(false);
                    }
                    catch (DbUpdateConcurrencyException)
                    {
                        _logger.LogDebug("Error updating user's last activity date due to concurrency conflict. This is an expected event.");
                    }
                }
            }

            if ((activityDate - lastActivityDate).TotalSeconds > 10)
            {
                SessionActivity?.Invoke(
                    this,
                    new SessionEventArgs
                    {
                        SessionInfo = session
                    });
            }

            return session;
        }

        internal async Task<string> GetAuthorizationToken(User user, string deviceId, string app, string appVersion, string deviceName)
        {
            // This should be validated above, but if it isn't don't delete all tokens.
            ArgumentException.ThrowIfNullOrEmpty(deviceId);

            var existing = _deviceManager.GetDevices(
                new DeviceQuery
                {
                    DeviceId = deviceId,
                    UserId = user.Id
                }).Items;

            foreach (var auth in existing)
            {
                try
                {
                    // Logout any existing sessions for the user on this device
                    await Logout(auth).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error while logging out existing session.");
                }
            }

            _logger.LogInformation("Creating new access token for user {0}", user.Id);
            var device = await _deviceManager.CreateDevice(new Device(user.Id, app, appVersion, deviceName, deviceId)).ConfigureAwait(false);

            return device.AccessToken;
        }
    }
}
