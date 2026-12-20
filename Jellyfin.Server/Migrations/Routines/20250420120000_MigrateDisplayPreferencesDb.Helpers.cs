using System;
using System.IO;
using System.Linq;
using Emby.Server.Implementations.Data;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Model.Dto;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Server.Migrations.Routines
{
    public partial class MigrateDisplayPreferencesDb
    {
        private bool IsUserDisplayPreferencesTableMissing(SqliteConnection connection, string dbFilePath)
        {
            var tableQuery = connection.Query("SELECT count(*) FROM sqlite_master WHERE type='table' AND name='userdisplaypreferences';");
            foreach (var row in tableQuery)
            {
                if (row.GetInt32(0) == 0)
                {
                    _logger.LogWarning("Table 'userdisplaypreferences' doesn't exist in {Path}, nothing to migrate", dbFilePath);
                    return true;
                }
            }

            return false;
        }

        private static void AddHomeSections(DisplayPreferences displayPreferences, DisplayPreferencesDto dto, HomeSectionType[] defaults)
        {
            for (int i = 0; i < 7; i++)
            {
                var key = "homesection" + i;
                dto.CustomPrefs.TryGetValue(key, out var homeSection);

                displayPreferences.HomeSections.Add(new HomeSection
                {
                    Order = i,
                    Type = Enum.TryParse<HomeSectionType>(homeSection, true, out var type) ? type : defaults[i]
                });

                dto.CustomPrefs.Remove(key);
            }
        }

        private static void AddLandingPreferences(JellyfinDbContext dbContext, DisplayPreferences displayPreferences, DisplayPreferencesDto dto)
        {
            foreach (var key in dto.CustomPrefs.Keys.Where(key => key.StartsWith("landing-", StringComparison.Ordinal)))
            {
                if (!Guid.TryParse(key.AsSpan().Slice("landing-".Length), out var landingItemId))
                {
                    continue;
                }

                var libraryDisplayPreferences = new ItemDisplayPreferences(displayPreferences.UserId, landingItemId, displayPreferences.Client)
                {
                    SortBy = dto.SortBy ?? "SortName",
                    SortOrder = dto.SortOrder,
                    RememberIndexing = dto.RememberIndexing,
                    RememberSorting = dto.RememberSorting,
                };

                if (Enum.TryParse<ViewType>(dto.ViewType, true, out var viewType))
                {
                    libraryDisplayPreferences.ViewType = viewType;
                }

                dto.CustomPrefs.Remove(key);
                dbContext.ItemDisplayPreferences.Add(libraryDisplayPreferences);
            }
        }

        private void RenameLegacyDatabase(string dbFilePath)
        {
            try
            {
                File.Move(dbFilePath, dbFilePath + ".old");

                var journalPath = dbFilePath + "-journal";
                if (File.Exists(journalPath))
                {
                    File.Move(journalPath, dbFilePath + ".old-journal");
                }
            }
            catch (IOException e)
            {
                _logger.LogError(e, "Error renaming legacy display preferences database to 'displaypreferences.db.old'");
            }
        }
    }
}
