#pragma warning disable RS0030 // Do not use banned APIs

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Emby.Server.Implementations.Data;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Extensions;
using Jellyfin.Server.Implementations.Item;
using Jellyfin.Server.ServerSetupApp;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Entities;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using BaseItemEntity = Jellyfin.Database.Implementations.Entities.BaseItemEntity;
using Chapter = Jellyfin.Database.Implementations.Entities.Chapter;

namespace Jellyfin.Server.Migrations.Routines;

internal partial class MigrateLibraryDb
{
    private void CleanupDatabase()
    {
        using (var operation = GetPreparedDbContext("Cleanup database"))
        {
            operation.JellyfinDbContext.AttachmentStreamInfos.ExecuteDelete();
            operation.JellyfinDbContext.BaseItems.ExecuteDelete();
            operation.JellyfinDbContext.ItemValues.ExecuteDelete();
            operation.JellyfinDbContext.UserData.ExecuteDelete();
            operation.JellyfinDbContext.MediaStreamInfos.ExecuteDelete();
            operation.JellyfinDbContext.Peoples.ExecuteDelete();
            operation.JellyfinDbContext.PeopleBaseItemMap.ExecuteDelete();
            operation.JellyfinDbContext.Chapters.ExecuteDelete();
            operation.JellyfinDbContext.AncestorIds.ExecuteDelete();
        }
    }

    private void MoveTypedBaseItems(SqliteConnection connection, HashSet<Guid> baseItemIds, Dictionary<string, BaseItemEntity> legacyBaseItemWithUserKeys)
    {
        using (var operation = GetPreparedDbContext("Moving TypedBaseItem"))
        {
            IDictionary<Guid, (BaseItemEntity BaseItem, string[] Keys)> allItemsLookup = new Dictionary<Guid, (BaseItemEntity BaseItem, string[] Keys)>();
            const string typedBaseItemsQuery =
            """
            SELECT guid, type, data, StartDate, EndDate, ChannelId, IsMovie,
            IsSeries, EpisodeTitle, IsRepeat, CommunityRating, CustomRating, IndexNumber, IsLocked, PreferredMetadataLanguage,
            PreferredMetadataCountryCode, Width, Height, DateLastRefreshed, Name, Path, PremiereDate, Overview, ParentIndexNumber,
            ProductionYear, OfficialRating, ForcedSortName, RunTimeTicks, Size, DateCreated, DateModified, Genres, ParentId, TopParentId,
            Audio, ExternalServiceId, IsInMixedFolder, DateLastSaved, LockedFields, Studios, Tags, TrailerTypes, OriginalTitle, PrimaryVersionId,
            DateLastMediaAdded, Album, LUFS, NormalizationGain, CriticRating, IsVirtualItem, SeriesName, UserDataKey, SeasonName, SeasonId, SeriesId,
            PresentationUniqueKey, InheritedParentalRatingValue, ExternalSeriesId, Tagline, ProviderIds, Images, ProductionLocations, ExtraIds, TotalBitrate,
            ExtraType, Artists, AlbumArtists, ExternalId, SeriesPresentationUniqueKey, ShowId, OwnerId, MediaType, SortName, CleanName, UnratedType, IsFolder FROM TypedBaseItems
            """;
            using (new TrackedMigrationStep("Loading TypedBaseItems", _logger))
            {
                foreach (SqliteDataReader dto in connection.Query(typedBaseItemsQuery))
                {
                    var baseItem = GetItem(dto);
                    allItemsLookup.Add(baseItem.BaseItem.Id, baseItem);
                }
            }

            bool DoesResolve(Guid? parentId, HashSet<(BaseItemEntity BaseItem, string[] Keys)> checkStack)
            {
                if (parentId is null)
                {
                    return true;
                }

                if (!allItemsLookup.TryGetValue(parentId.Value, out var parent))
                {
                    return false; // item is detached and has no root anymore.
                }

                if (!checkStack.Add(parent))
                {
                    return false; // recursive structure. Abort.
                }

                return DoesResolve(parent.BaseItem.ParentId, checkStack);
            }

            using (new TrackedMigrationStep("Clean TypedBaseItems hierarchy", _logger))
            {
                var checkStack = new HashSet<(BaseItemEntity BaseItem, string[] Keys)>();

                foreach (var item in allItemsLookup)
                {
                    var cachedItem = item.Value;
                    if (DoesResolve(cachedItem.BaseItem.ParentId, checkStack))
                    {
                        checkStack.Add(cachedItem);
                        operation.JellyfinDbContext.BaseItems.Add(cachedItem.BaseItem);
                        baseItemIds.Add(cachedItem.BaseItem.Id);
                        foreach (var dataKey in cachedItem.Keys)
                        {
                            legacyBaseItemWithUserKeys[dataKey] = cachedItem.BaseItem;
                        }
                    }

                    checkStack.Clear();
                }
            }

            using (new TrackedMigrationStep($"Saving {operation.JellyfinDbContext.BaseItems.Local.Count} BaseItem entries", _logger))
            {
                operation.JellyfinDbContext.SaveChanges();
            }

            allItemsLookup.Clear();
        }
    }

    private void MoveItemValues(SqliteConnection connection, HashSet<Guid> baseItemIds)
    {
        using (var operation = GetPreparedDbContext("Moving ItemValues"))
        {
            // do not migrate inherited types as they are now properly mapped in search and lookup.
            const string itemValueQuery =
            """
            SELECT ItemId, Type, Value, CleanValue FROM ItemValues
                        WHERE Type <> 6 AND EXISTS(SELECT 1 FROM TypedBaseItems WHERE TypedBaseItems.guid = ItemValues.ItemId)
            """;

            // EFCores local lookup sucks. We cannot use context.ItemValues.Local here because its just super slow.
            var localItems = new Dictionary<(int Type, string Value), (Database.Implementations.Entities.ItemValue ItemValue, List<Guid> ItemIds)>();
            using (new TrackedMigrationStep("Loading ItemValues", _logger))
            {
                foreach (SqliteDataReader dto in connection.Query(itemValueQuery))
                {
                    var itemId = dto.GetGuid(0);
                    if (!baseItemIds.Contains(itemId))
                    {
                        continue;
                    }

                    var entity = GetItemValue(dto);
                    var key = ((int)entity.Type, entity.Value);
                    if (!localItems.TryGetValue(key, out var existing))
                    {
                        localItems[key] = existing = (entity, []);
                    }

                    existing.ItemIds.Add(itemId);
                }

                foreach (var item in localItems)
                {
                    operation.JellyfinDbContext.ItemValues.Add(item.Value.ItemValue);
                    operation.JellyfinDbContext.ItemValuesMap.AddRange(item.Value.ItemIds.Distinct().Select(f => new ItemValueMap()
                    {
                        Item = null!,
                        ItemValue = null!,
                        ItemId = f,
                        ItemValueId = item.Value.ItemValue.ItemValueId
                    }));
                }
            }

            using (new TrackedMigrationStep($"Saving {operation.JellyfinDbContext.ItemValues.Local.Count} ItemValues entries", _logger))
            {
                operation.JellyfinDbContext.SaveChanges();
            }
        }
    }

    private void MoveUserData(SqliteConnection connection, HashSet<Guid> baseItemIds, Dictionary<string, BaseItemEntity> legacyBaseItemWithUserKeys)
    {
        using (var operation = GetPreparedDbContext("Moving UserData"))
        {
            var queryResult = connection.Query(
            """
            SELECT key, userId, rating, played, playCount, isFavorite, playbackPositionTicks, lastPlayedDate, AudioStreamIndex, SubtitleStreamIndex FROM UserDatas

            WHERE EXISTS(SELECT 1 FROM TypedBaseItems WHERE TypedBaseItems.UserDataKey = UserDatas.key)
            """);

            using (new TrackedMigrationStep("Loading UserData", _logger))
            {
                var users = operation.JellyfinDbContext.Users.AsNoTracking().ToArray();
                var userIdBlacklist = new HashSet<int>();

                var import = new UserDataImport(users, userIdBlacklist, legacyBaseItemWithUserKeys, baseItemIds);

                foreach (var entity in queryResult)
                {
                    AddUserData(entity, operation, import);
                }
            }

            legacyBaseItemWithUserKeys.Clear();

            using (new TrackedMigrationStep($"Saving {operation.JellyfinDbContext.UserData.Local.Count} UserData entries", _logger))
            {
                operation.JellyfinDbContext.SaveChanges();
            }
        }
    }

    private void AddUserData(SqliteDataReader entity, DatabaseMigrationStep operation, UserDataImport import)
    {
        var userData = GetUserData(import.Users, entity, import.UserIdBlacklist, _logger);
        if (userData is null)
        {
            var userDataId = entity.GetString(0);
            var internalUserId = entity.GetInt32(1);

            if (!import.UserIdBlacklist.Contains(internalUserId))
            {
                _logger.LogError("Was not able to migrate user data with key {0} because its id {InternalId} does not match any existing user.", userDataId, internalUserId);
                import.UserIdBlacklist.Add(internalUserId);
            }

            return;
        }

        if (!import.LegacyBaseItemWithUserKeys.TryGetValue(userData.CustomDataKey!, out var refItem))
        {
            _logger.LogError("Was not able to migrate user data with key {0} because it does not reference a valid BaseItem.", entity.GetString(0));
            return;
        }

        if (!import.BaseItemIds.Contains(refItem.Id))
        {
            return;
        }

        userData.ItemId = refItem.Id;
        operation.JellyfinDbContext.UserData.Add(userData);
    }

    private void MoveMediaStreamInfos(SqliteConnection connection, HashSet<Guid> baseItemIds)
    {
        using (var operation = GetPreparedDbContext("Moving MediaStreamInfos"))
        {
            const string mediaStreamQuery =
            """
            SELECT ItemId, StreamIndex, StreamType, Codec, Language, ChannelLayout, Profile, AspectRatio, Path,
            IsInterlaced, BitRate, Channels, SampleRate, IsDefault, IsForced, IsExternal, Height, Width,
            AverageFrameRate, RealFrameRate, Level, PixelFormat, BitDepth, IsAnamorphic, RefFrames, CodecTag,
            Comment, NalLengthSize, IsAvc, Title, TimeBase, CodecTimeBase, ColorPrimaries, ColorSpace, ColorTransfer,
            DvVersionMajor, DvVersionMinor, DvProfile, DvLevel, RpuPresentFlag, ElPresentFlag, BlPresentFlag, DvBlSignalCompatibilityId, IsHearingImpaired
            FROM MediaStreams
            WHERE EXISTS(SELECT 1 FROM TypedBaseItems WHERE TypedBaseItems.guid = MediaStreams.ItemId)
            """;

            using (new TrackedMigrationStep("Loading MediaStreamInfos", _logger))
            {
                foreach (SqliteDataReader dto in connection.Query(mediaStreamQuery))
                {
                    var entity = GetMediaStream(dto);
                    if (!baseItemIds.Contains(entity.ItemId))
                    {
                        continue;
                    }

                    operation.JellyfinDbContext.MediaStreamInfos.Add(entity);
                }
            }

            using (new TrackedMigrationStep($"Saving {operation.JellyfinDbContext.MediaStreamInfos.Local.Count} MediaStreamInfos entries", _logger))
            {
                operation.JellyfinDbContext.SaveChanges();
            }
        }
    }

    private void MoveAttachmentStreamInfos(SqliteConnection connection, HashSet<Guid> baseItemIds)
    {
        using (var operation = GetPreparedDbContext("Moving AttachmentStreamInfos"))
        {
            const string mediaAttachmentQuery =
            """
            SELECT ItemId, AttachmentIndex, Codec, CodecTag, Comment, filename, MIMEType
            FROM mediaattachments
            WHERE EXISTS(SELECT 1 FROM TypedBaseItems WHERE TypedBaseItems.guid = mediaattachments.ItemId)
            """;

            using (new TrackedMigrationStep("Loading AttachmentStreamInfos", _logger))
            {
                foreach (SqliteDataReader dto in connection.Query(mediaAttachmentQuery))
                {
                    var entity = GetMediaAttachment(dto);
                    if (!baseItemIds.Contains(entity.ItemId))
                    {
                        continue;
                    }

                    operation.JellyfinDbContext.AttachmentStreamInfos.Add(entity);
                }
            }

            using (new TrackedMigrationStep($"Saving {operation.JellyfinDbContext.AttachmentStreamInfos.Local.Count} AttachmentStreamInfos entries", _logger))
            {
                operation.JellyfinDbContext.SaveChanges();
            }
        }
    }

    private void MovePeople(SqliteConnection connection, HashSet<Guid> baseItemIds)
    {
        using (var operation = GetPreparedDbContext("Moving People"))
        {
            const string personsQuery =
            """
            SELECT ItemId, Name, Role, PersonType, SortOrder, ListOrder FROM People
            WHERE EXISTS(SELECT 1 FROM TypedBaseItems WHERE TypedBaseItems.guid = People.ItemId)
            """;

            var peopleCache = new Dictionary<string, (People Person, List<PeopleBaseItemMap> Items)>();

            using (new TrackedMigrationStep("Loading People", _logger))
            {
                foreach (SqliteDataReader reader in connection.Query(personsQuery))
                {
                    AddPersonMap(reader, baseItemIds, peopleCache);
                }

                foreach (var item in peopleCache)
                {
                    operation.JellyfinDbContext.Peoples.Add(item.Value.Person);
                    operation.JellyfinDbContext.PeopleBaseItemMap.AddRange(item.Value.Items.DistinctBy(e => (e.ItemId, e.PeopleId)));
                }

                peopleCache.Clear();
            }

            using (new TrackedMigrationStep($"Saving {operation.JellyfinDbContext.Peoples.Local.Count} People entries and {operation.JellyfinDbContext.PeopleBaseItemMap.Local.Count} maps", _logger))
            {
                operation.JellyfinDbContext.SaveChanges();
            }
        }
    }

    private void AddPersonMap(SqliteDataReader reader, HashSet<Guid> baseItemIds, Dictionary<string, (People Person, List<PeopleBaseItemMap> Items)> peopleCache)
    {
        var itemId = reader.GetGuid(0);
        if (!baseItemIds.Contains(itemId))
        {
            _logger.LogError("Not saving person {0} because it's not in use by any BaseItem", reader.GetString(1));
            return;
        }

        var entity = GetPerson(reader);
        if (!peopleCache.TryGetValue(entity.Name + "|" + entity.PersonType, out var personCache))
        {
            peopleCache[entity.Name + "|" + entity.PersonType] = personCache = (entity, []);
        }

        if (reader.TryGetString(2, out var role))
        {
        }

        int? sortOrder = reader.IsDBNull(4) ? null : reader.GetInt32(4);
        int? listOrder = reader.IsDBNull(5) ? null : reader.GetInt32(5);

        personCache.Items.Add(new PeopleBaseItemMap()
        {
            Item = null!,
            ItemId = itemId,
            People = null!,
            PeopleId = personCache.Person.Id,
            ListOrder = listOrder,
            SortOrder = sortOrder,
            Role = role
        });
    }

    private void MoveChapters(SqliteConnection connection, HashSet<Guid> baseItemIds)
    {
        using (var operation = GetPreparedDbContext("Moving Chapters"))
        {
            const string chapterQuery =
            """
            SELECT ItemId,StartPositionTicks,Name,ImagePath,ImageDateModified,ChapterIndex from Chapters2
            WHERE EXISTS(SELECT 1 FROM TypedBaseItems WHERE TypedBaseItems.guid = Chapters2.ItemId)
            """;

            using (new TrackedMigrationStep("Loading Chapters", _logger))
            {
                foreach (SqliteDataReader dto in connection.Query(chapterQuery))
                {
                    var chapter = GetChapter(dto);
                    if (!baseItemIds.Contains(chapter.ItemId))
                    {
                        continue;
                    }

                    operation.JellyfinDbContext.Chapters.Add(chapter);
                }
            }

            using (new TrackedMigrationStep($"Saving {operation.JellyfinDbContext.Chapters.Local.Count} Chapters entries", _logger))
            {
                operation.JellyfinDbContext.SaveChanges();
            }
        }
    }

    private void MoveAncestorIds(SqliteConnection connection, HashSet<Guid> baseItemIds)
    {
        using (var operation = GetPreparedDbContext("Moving AncestorIds"))
        {
            const string ancestorIdsQuery =
            """
            SELECT ItemId, AncestorId, AncestorIdText FROM AncestorIds
            WHERE
            EXISTS(SELECT 1 FROM TypedBaseItems WHERE TypedBaseItems.guid = AncestorIds.ItemId)
            AND
            EXISTS(SELECT 1 FROM TypedBaseItems WHERE TypedBaseItems.guid = AncestorIds.AncestorId)
            """;

            using (new TrackedMigrationStep("Loading AncestorIds", _logger))
            {
                foreach (SqliteDataReader dto in connection.Query(ancestorIdsQuery))
                {
                    var ancestorId = GetAncestorId(dto);
                    if (!baseItemIds.Contains(ancestorId.ItemId) || !baseItemIds.Contains(ancestorId.ParentItemId))
                    {
                        continue;
                    }

                    operation.JellyfinDbContext.AncestorIds.Add(ancestorId);
                }
            }

            using (new TrackedMigrationStep($"Saving {operation.JellyfinDbContext.AncestorIds.Local.Count} AncestorId entries", _logger))
            {
                operation.JellyfinDbContext.SaveChanges();
            }
        }
    }

    private void CheckpointLibraryDb(string libraryDbPath)
    {
        using (var checkpointConnection = new SqliteConnection($"Filename={libraryDbPath}"))
        {
            checkpointConnection.Open();
            using var cmd = checkpointConnection.CreateCommand();
            cmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
            cmd.ExecuteNonQuery();
        }
    }

    private readonly record struct UserDataImport(User[] Users, HashSet<int> UserIdBlacklist, Dictionary<string, BaseItemEntity> LegacyBaseItemWithUserKeys, HashSet<Guid> BaseItemIds);
}
