#pragma warning disable CS1591

using System;
using System.Collections.Generic;
using System.Net;
using System.Threading.Tasks;
using Jellyfin.Data.Queries;
using Jellyfin.Database.Implementations;
using Jellyfin.Extensions;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Devices;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Net.Http.Headers;

namespace Jellyfin.Server.Implementations.Security
{
    public partial class AuthorizationContext : IAuthorizationContext
    {
        private readonly IDbContextFactory<JellyfinDbContext> _jellyfinDbProvider;
        private readonly IUserManager _userManager;
        private readonly IDeviceManager _deviceManager;
        private readonly IServerApplicationHost _serverApplicationHost;
        private readonly IServerConfigurationManager _configurationManager;

        public AuthorizationContext(
            IDbContextFactory<JellyfinDbContext> jellyfinDb,
            IUserManager userManager,
            IDeviceManager deviceManager,
            IServerApplicationHost serverApplicationHost,
            IServerConfigurationManager configurationManager)
        {
            _jellyfinDbProvider = jellyfinDb;
            _userManager = userManager;
            _deviceManager = deviceManager;
            _serverApplicationHost = serverApplicationHost;
            _configurationManager = configurationManager;
        }

        public Task<AuthorizationInfo> GetAuthorizationInfo(HttpContext requestContext)
        {
            if (requestContext.Request.HttpContext.Items.TryGetValue("AuthorizationInfo", out var cached) && cached is not null)
            {
                return Task.FromResult((AuthorizationInfo)cached); // Cache should never contain null
            }

            return GetAuthorization(requestContext);
        }

        public async Task<AuthorizationInfo> GetAuthorizationInfo(HttpRequest requestContext)
        {
            var auth = GetAuthorizationDictionary(requestContext);
            var authInfo = await GetAuthorizationInfoFromDictionary(auth, requestContext.Headers, requestContext.Query).ConfigureAwait(false);
            return authInfo;
        }

        /// <summary>
        /// Gets the authorization.
        /// </summary>
        /// <param name="httpContext">The HTTP context.</param>
        /// <returns>Dictionary{System.StringSystem.String}.</returns>
        private async Task<AuthorizationInfo> GetAuthorization(HttpContext httpContext)
        {
            var authInfo = await GetAuthorizationInfo(httpContext.Request).ConfigureAwait(false);

            httpContext.Request.HttpContext.Items["AuthorizationInfo"] = authInfo;
            return authInfo;
        }

        private async Task<AuthorizationInfo> GetAuthorizationInfoFromDictionary(
            Dictionary<string, string>? auth,
            IHeaderDictionary headers,
            IQueryCollection queryString)
        {
            string? deviceId = null;
            string? deviceName = null;
            string? client = null;
            string? version = null;
            string? token = null;

            if (auth is not null)
            {
                auth.TryGetValue("DeviceId", out deviceId);
                auth.TryGetValue("Device", out deviceName);
                auth.TryGetValue("Client", out client);
                auth.TryGetValue("Version", out version);
                auth.TryGetValue("Token", out token);
            }

            token = ResolveFallbackToken(token, headers, queryString);

            var authInfo = new AuthorizationInfo
            {
                Client = client,
                Device = deviceName,
                DeviceId = deviceId,
                Version = version,
                Token = token,
                IsAuthenticated = false
            };

            if (!authInfo.HasToken)
            {
                // Request doesn't contain a token.
                return authInfo;
            }

            var dbContext = await _jellyfinDbProvider.CreateDbContextAsync().ConfigureAwait(false);
            await using (dbContext.ConfigureAwait(false))
            {
                var device = _deviceManager.GetDevices(
                    new DeviceQuery { AccessToken = token }).Items.FirstOrDefault();

                if (device is not null)
                {
                    await ApplyDeviceAuthorization(authInfo, device).ConfigureAwait(false);
                }
                else
                {
                    await ApplyApiKeyAuthorization(dbContext, authInfo, token).ConfigureAwait(false);
                }

                return authInfo;
            }
        }

        private string? ResolveFallbackToken(string? token, IHeaderDictionary headers, IQueryCollection queryString)
        {
            if (_configurationManager.Configuration.EnableLegacyAuthorization && string.IsNullOrEmpty(token))
            {
                token = headers["X-Emby-Token"];
            }

            if (_configurationManager.Configuration.EnableLegacyAuthorization && string.IsNullOrEmpty(token))
            {
                token = headers["X-MediaBrowser-Token"];
            }

            if (string.IsNullOrEmpty(token))
            {
                token = queryString["ApiKey"];
            }

            if (_configurationManager.Configuration.EnableLegacyAuthorization && string.IsNullOrEmpty(token))
            {
                token = queryString["api_key"];
            }

            return token;
        }

        private async Task ApplyDeviceAuthorization(AuthorizationInfo authInfo, Jellyfin.Database.Implementations.Entities.Security.Device device)
        {
            authInfo.IsAuthenticated = true;
            var updateToken = false;

            // TODO: Remove these checks for IsNullOrWhiteSpace
            if (string.IsNullOrWhiteSpace(authInfo.Client))
            {
                authInfo.Client = device.AppName;
            }

            if (string.IsNullOrWhiteSpace(authInfo.DeviceId))
            {
                authInfo.DeviceId = device.DeviceId;
            }

            // Temporary. TODO - allow clients to specify that the token has been shared with a casting device
            var allowTokenInfoUpdate = !authInfo.Client.Contains("chromecast", StringComparison.OrdinalIgnoreCase);

            updateToken = ApplyDeviceName(authInfo, device, allowTokenInfoUpdate, updateToken);

            if (string.IsNullOrWhiteSpace(authInfo.Version))
            {
                authInfo.Version = device.AppVersion;
            }
            else if (!string.Equals(authInfo.Version, device.AppVersion, StringComparison.OrdinalIgnoreCase))
            {
                if (allowTokenInfoUpdate)
                {
                    updateToken = true;
                    device.AppVersion = authInfo.Version;
                }
            }

            if ((DateTime.UtcNow - device.DateLastActivity).TotalMinutes > 3)
            {
                device.DateLastActivity = DateTime.UtcNow;
                updateToken = true;
            }

            authInfo.User = _userManager.GetUserById(device.UserId);

            if (updateToken)
            {
                await _deviceManager.UpdateDevice(device).ConfigureAwait(false);
            }
        }

        private static bool ApplyDeviceName(AuthorizationInfo authInfo, Jellyfin.Database.Implementations.Entities.Security.Device device, bool allowTokenInfoUpdate, bool updateToken)
        {
            if (string.IsNullOrWhiteSpace(authInfo.Device))
            {
                authInfo.Device = device.DeviceName;
            }
            else if (!string.Equals(authInfo.Device, device.DeviceName, StringComparison.OrdinalIgnoreCase))
            {
                if (allowTokenInfoUpdate)
                {
                    updateToken = true;
                    device.DeviceName = authInfo.Device;
                }
            }

            return updateToken;
        }

        private async Task ApplyApiKeyAuthorization(JellyfinDbContext dbContext, AuthorizationInfo authInfo, string? token)
        {
            var key = await dbContext.ApiKeys.FirstOrDefaultAsync(apiKey => apiKey.AccessToken == token).ConfigureAwait(false);
            if (key is not null)
            {
                authInfo.IsAuthenticated = true;
                authInfo.Client = key.Name;
                authInfo.Token = key.AccessToken;
                if (string.IsNullOrWhiteSpace(authInfo.DeviceId))
                {
                    authInfo.DeviceId = _serverApplicationHost.SystemId;
                }

                if (string.IsNullOrWhiteSpace(authInfo.Device))
                {
                    authInfo.Device = _serverApplicationHost.Name;
                }

                if (string.IsNullOrWhiteSpace(authInfo.Version))
                {
                    authInfo.Version = _serverApplicationHost.ApplicationVersionString;
                }

                authInfo.IsApiKey = true;
            }
        }
    }
}
