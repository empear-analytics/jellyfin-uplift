using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Emby.Server.Implementations.Data;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Dto;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Server.Migrations.Routines
{
    /// <summary>
    /// The migration routine for migrating the display preferences database to EF Core.
    /// </summary>
#pragma warning disable CS0618 // Type or member is obsolete
    [JellyfinMigration("2025-04-20T12:00:00", nameof(MigrateDisplayPreferencesDb), "06387815-C3CC-421F-A888-FB5F9992BEA8")]
    public partial class MigrateDisplayPreferencesDb : IMigrationRoutine
#pragma warning restore CS0618 // Type or member is obsolete
    {
        private const string DbFilename = "displaypreferences.db";

        private readonly ILogger<MigrateDisplayPreferencesDb> _logger;
        private readonly IServerApplicationPaths _paths;
        private readonly IDbContextFactory<JellyfinDbContext> _provider;
        private readonly JsonSerializerOptions _jsonOptions;
        private readonly IUserManager _userManager;

        /// <summary>
        /// Initializes a new instance of the <see cref="MigrateDisplayPreferencesDb"/> class.
        /// </summary>
        /// <param name="logger">The logger.</param>
        /// <param name="paths">The server application paths.</param>
        /// <param name="provider">The database provider.</param>
        /// <param name="userManager">The user manager.</param>
        public MigrateDisplayPreferencesDb(
            ILogger<MigrateDisplayPreferencesDb> logger,
            IServerApplicationPaths paths,
            IDbContextFactory<JellyfinDbContext> provider,
            IUserManager userManager)
        {
            _logger = logger;
            _paths = paths;
            _provider = provider;
            _userManager = userManager;
            _jsonOptions = new JsonSerializerOptions();
            _jsonOptions.Converters.Add(new JsonStringEnumConverter());
        }

        /// <inheritdoc />
        public void Perform()
        {
            HomeSectionType[] defaults =
            {
                HomeSectionType.SmallLibraryTiles,
                HomeSectionType.Resume,
                HomeSectionType.ResumeAudio,
                HomeSectionType.LiveTv,
                HomeSectionType.NextUp,
                HomeSectionType.LatestMedia,
                HomeSectionType.None,
            };

            var chromecastDict = new Dictionary<string, ChromecastVersion>(StringComparer.OrdinalIgnoreCase)
            {
                { "stable", ChromecastVersion.Stable },
                { "nightly", ChromecastVersion.Unstable },
                { "unstable", ChromecastVersion.Unstable }
            };

            var displayPrefs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var customDisplayPrefs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var dbFilePath = Path.Combine(_paths.DataPath, DbFilename);

            if (!File.Exists(dbFilePath))
            {
                _logger.LogWarning("{Path} doesn't exist, nothing to migrate", dbFilePath);
                return;
            }

            using (var connection = new SqliteConnection($"Filename={dbFilePath}"))
            {
                connection.Open();

                if (IsUserDisplayPreferencesTableMissing(connection, dbFilePath))
                {
                    return;
                }

                using var dbContext = _provider.CreateDbContext();

                var results = connection.Query("SELECT * FROM userdisplaypreferences");
                var state = new MigrationState(defaults, chromecastDict, displayPrefs, customDisplayPrefs);
                foreach (var result in results)
                {
                    MigrateDisplayPreference(result, dbContext, state);
                }

                dbContext.SaveChanges();
            }

            RenameLegacyDatabase(dbFilePath);
        }

        private void MigrateDisplayPreference(SqliteDataReader result, JellyfinDbContext dbContext, MigrationState state)
        {
            var dto = JsonSerializer.Deserialize<DisplayPreferencesDto>(result.GetStream(3), _jsonOptions);
            if (dto is null)
            {
                return;
            }

            var itemId = result.GetGuid(1);
            var dtoUserId = itemId;
            var client = result.GetString(2);
            var displayPreferencesKey = $"{dtoUserId}|{itemId}|{client}";
            if (state.DisplayPrefs.Contains(displayPreferencesKey))
            {
                // Duplicate display preference.
                return;
            }

            state.DisplayPrefs.Add(displayPreferencesKey);
            var existingUser = _userManager.GetUserById(dtoUserId);
            if (existingUser is null)
            {
                _logger.LogWarning("User with ID {UserId} does not exist in the database, skipping migration.", dtoUserId);
                return;
            }

            var chromecastVersion = TakeChromecastVersion(dto, state);

            var displayPreferences = CreateDisplayPreferences(new DisplayPreferencesContext(dto, dtoUserId, itemId, client, chromecastVersion));

            dto.CustomPrefs.Remove("skipForwardLength");
            dto.CustomPrefs.Remove("skipBackLength");
            dto.CustomPrefs.Remove("enableNextVideoInfoOverlay");
            dto.CustomPrefs.Remove("dashboardtheme");
            dto.CustomPrefs.Remove("tvhome");

            AddHomeSections(displayPreferences, dto, state.Defaults);

            var defaultLibraryPrefs = new ItemDisplayPreferences(displayPreferences.UserId, Guid.Empty, displayPreferences.Client)
            {
                SortBy = dto.SortBy ?? "SortName",
                SortOrder = dto.SortOrder,
                RememberIndexing = dto.RememberIndexing,
                RememberSorting = dto.RememberSorting,
            };

            dbContext.Add(defaultLibraryPrefs);

            AddLandingPreferences(dbContext, displayPreferences, dto);

            foreach (var (key, value) in dto.CustomPrefs)
            {
                // Custom display preferences can have a key collision.
                var indexKey = $"{displayPreferences.UserId}|{itemId}|{displayPreferences.Client}|{key}";
                if (!state.CustomDisplayPrefs.Contains(indexKey))
                {
                    dbContext.Add(new CustomItemDisplayPreferences(displayPreferences.UserId, itemId, displayPreferences.Client, key, value));
                    state.CustomDisplayPrefs.Add(indexKey);
                }
            }

            dbContext.Add(displayPreferences);
        }

        private static ChromecastVersion TakeChromecastVersion(DisplayPreferencesDto dto, MigrationState state)
        {
            var chromecastVersion = dto.CustomPrefs.TryGetValue("chromecastVersion", out var version)
                                    && !string.IsNullOrEmpty(version)
                ? state.ChromecastDict[version]
                : ChromecastVersion.Stable;
            dto.CustomPrefs.Remove("chromecastVersion");
            return chromecastVersion;
        }

        private static DisplayPreferences CreateDisplayPreferences(DisplayPreferencesContext context)
        {
            var displayPreferences = new DisplayPreferences(context.DtoUserId, context.ItemId, context.Client)
            {
                IndexBy = Enum.TryParse<IndexingKind>(context.Dto.IndexBy, true, out var indexBy) ? indexBy : null,
                ShowBackdrop = context.Dto.ShowBackdrop,
                ShowSidebar = context.Dto.ShowSidebar,
                ScrollDirection = context.Dto.ScrollDirection,
                ChromecastVersion = context.ChromecastVersion,
                SkipForwardLength = context.Dto.CustomPrefs.TryGetValue("skipForwardLength", out var length) && int.TryParse(length, out var skipForwardLength)
                    ? skipForwardLength
                    : 30000,
                SkipBackwardLength = context.Dto.CustomPrefs.TryGetValue("skipBackLength", out length) && int.TryParse(length, out var skipBackwardLength)
                    ? skipBackwardLength
                    : 10000,
                EnableNextVideoInfoOverlay = IsNextVideoInfoOverlayEnabled(context.Dto.CustomPrefs),
                DashboardTheme = context.Dto.CustomPrefs.TryGetValue("dashboardtheme", out var theme) ? theme : string.Empty,
                TvHome = context.Dto.CustomPrefs.TryGetValue("tvhome", out var home) ? home : string.Empty
            };

            return displayPreferences;
        }

        private static bool IsNextVideoInfoOverlayEnabled(Dictionary<string, string?> customPrefs)
        {
            return !customPrefs.TryGetValue("enableNextVideoInfoOverlay", out var enabled) || string.IsNullOrEmpty(enabled) || bool.Parse(enabled);
        }

        private readonly record struct MigrationState(HomeSectionType[] Defaults, Dictionary<string, ChromecastVersion> ChromecastDict, HashSet<string> DisplayPrefs, HashSet<string> CustomDisplayPrefs);

        private readonly record struct DisplayPreferencesContext(DisplayPreferencesDto Dto, Guid DtoUserId, Guid ItemId, string Client, ChromecastVersion ChromecastVersion);
    }
}
