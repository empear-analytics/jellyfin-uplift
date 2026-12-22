using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations;
using Jellyfin.Server.Migrations.Routines;
using MediaBrowser.Controller;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// The migration that moves the library of an older server from its library.db into the server's
/// database: run with no library.db, then with one holding a folder, a movie in it with genres,
/// studios, tags, provider ids, images, user data, streams, an attachment, people and chapters, a
/// song with artists and loudness, an episode whose parent no longer exists, and two folders that
/// are each other's parent; with item values, user data of a user that does not exist, user data
/// of an unknown key, streams of an item that does not exist and ancestors; first with a locked
/// field the server does not know, then with known ones. Recorded: what each run does, what the
/// server's database holds after it, and which old files remain.
/// </summary>
/// <remarks>
/// As in <see cref="MergeDuplicatePeopleAcceptanceTests"/>, the routine is run in a scope of the
/// server's container; the old database is written with the tables and columns it reads. The
/// migration replaces the whole library, so this class has a server of its own, and the state is
/// read from the database. The migration sets a flag that makes a later migration skip itself;
/// it is put back afterwards.
/// </remarks>
public sealed class LibraryDbMigrationAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "LibraryDbMigration";

    private const string ItemColumns =
        "guid, type, data, StartDate, EndDate, ChannelId, IsMovie, IsSeries, EpisodeTitle, IsRepeat, CommunityRating, CustomRating, IndexNumber, IsLocked, PreferredMetadataLanguage, "
        + "PreferredMetadataCountryCode, Width, Height, DateLastRefreshed, Name, Path, PremiereDate, Overview, ParentIndexNumber, "
        + "ProductionYear, OfficialRating, ForcedSortName, RunTimeTicks, Size, DateCreated, DateModified, Genres, ParentId, TopParentId, "
        + "Audio, ExternalServiceId, IsInMixedFolder, DateLastSaved, LockedFields, Studios, Tags, TrailerTypes, OriginalTitle, PrimaryVersionId, "
        + "DateLastMediaAdded, Album, LUFS, NormalizationGain, CriticRating, IsVirtualItem, SeriesName, UserDataKey, SeasonName, SeasonId, SeriesId, "
        + "PresentationUniqueKey, InheritedParentalRatingValue, ExternalSeriesId, Tagline, ProviderIds, Images, ProductionLocations, ExtraIds, TotalBitrate, "
        + "ExtraType, Artists, AlbumArtists, ExternalId, SeriesPresentationUniqueKey, ShowId, OwnerId, MediaType, SortName, CleanName, UnratedType, IsFolder";

    private const string StreamColumns =
        "ItemId, StreamIndex, StreamType, Codec, Language, ChannelLayout, Profile, AspectRatio, Path, "
        + "IsInterlaced, BitRate, Channels, SampleRate, IsDefault, IsForced, IsExternal, Height, Width, "
        + "AverageFrameRate, RealFrameRate, Level, PixelFormat, BitDepth, IsAnamorphic, RefFrames, CodecTag, "
        + "Comment, NalLengthSize, IsAvc, Title, TimeBase, CodecTimeBase, ColorPrimaries, ColorSpace, ColorTransfer, "
        + "DvVersionMajor, DvVersionMinor, DvProfile, DvLevel, RpuPresentFlag, ElPresentFlag, BlPresentFlag, DvBlSignalCompatibilityId, IsHearingImpaired";

    private readonly AcceptanceApplicationFactory _factory;

    public LibraryDbMigrationAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task LibraryDbMigration_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var admin = Guid.Parse(JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>());
        var dataPath = _factory.Services.GetRequiredService<IServerApplicationPaths>().DataPath;
        var oldDb = Path.Combine(dataPath, "library.db");
        var dbFactory = _factory.Services.GetRequiredService<IDbContextFactory<JellyfinDbContext>>();
        var flag = typeof(MergeDuplicatePeople).Assembly.GetType("Jellyfin.Server.Migrations.Routines.ReseedFolderFlag", true)!
            .GetProperty("RerunGuardFlag", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!;
        var flagBefore = flag.GetValue(null);

        long adminInternal;
        var context0 = await dbFactory.CreateDbContextAsync(token);
        await using (context0)
        {
            adminInternal = (await context0.Users.AsNoTracking().SingleAsync(u => u.Id.Equals(admin), token)).InternalId;
        }

        var ids = new[] { "folder", "movie", "song", "orphan", "loop one", "loop two", "missing" }
            .Select((name, i) => (name, id: Guid.Parse($"c0ffee00-0000-4000-8000-00000000000{i + 1}")))
            .ToDictionary(p => p.name, p => p.id);
        string Label(Guid id) => ids.FirstOrDefault(p => p.Value.Equals(id)).Key ?? "another item";

        async Task WriteAsync(string sql, string lockedFields)
        {
            using var connection = new SqliteConnection($"Data Source={oldDb};Pooling=False");
            await connection.OpenAsync(token);
            using var command = connection.CreateCommand();

            // Only the constant statements of this test are passed in.
#pragma warning disable CA2100
            command.CommandText = sql;
#pragma warning restore CA2100
            foreach (var (name, id) in ids)
            {
                command.Parameters.AddWithValue("$" + name.Replace(" ", string.Empty, StringComparison.Ordinal), id);
            }

            command.Parameters.AddWithValue("$admin", adminInternal);
            command.Parameters.AddWithValue("$locked", lockedFields);
            command.Parameters.AddWithValue("$images", "/old/images/poster.jpg*637134336000000000*Primary*300*450|/old/images/fanart.jpg*637134336000000000*Backdrop|broken|/old/images/bad.jpg*notticks*Primary");
            await command.ExecuteNonQueryAsync(token);
        }

        void Migrate()
        {
            var type = typeof(MergeDuplicatePeople).Assembly.GetType("Jellyfin.Server.Migrations.Routines.MigrateLibraryDb", true)!;
            using var scope = _factory.Services.CreateScope();
            var routine = ActivatorUtilities.CreateInstance(scope.ServiceProvider, type);
            type.GetMethod("Perform")!.Invoke(routine, null);
        }

        async Task NoteAsync(string title)
        {
            recorder.Note("-- " + title);
            var context = await dbFactory.CreateDbContextAsync(token);
            await using (context)
            {
                var known = ids.Values.ToArray();
                var items = await context.BaseItems.AsNoTracking().Where(b => known.Contains(b.Id)).ToListAsync(token);
                foreach (var item in items.OrderBy(i => Label(i.Id), StringComparer.Ordinal))
                {
                    recorder.Note($"{Label(item.Id)}: {item.Type.Split('.')[^1]} '{item.Name}', parent {(item.ParentId is null ? "none" : Label(item.ParentId.Value))}, folder {item.IsFolder}, year {item.ProductionYear?.ToString(CultureInfo.InvariantCulture) ?? "none"}, premiere {item.PremiereDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "none"}, overview {item.Overview ?? "none"}, genres {item.Genres ?? "none"}, studios {item.Studios ?? "none"}, tags {item.Tags ?? "none"}, artists {item.Artists ?? "none"}, album artists {item.AlbumArtists ?? "none"}, album {item.Album ?? "none"}, loudness {item.LUFS?.ToString(CultureInfo.InvariantCulture) ?? "none"}, virtual {item.IsVirtualItem}, media type {item.MediaType ?? "none"}");
                }

                var providers = await context.BaseItemProviders.AsNoTracking().Where(p => known.Contains(p.ItemId)).ToListAsync(token);
                recorder.Note($"items in the server's database: {(await context.BaseItems.AnyAsync(token) ? "some" : "none")}");
                recorder.Note($"provider ids: {string.Join(", ", providers.Select(p => $"{Label(p.ItemId)} {p.ProviderId}={p.ProviderValue}").Order(StringComparer.Ordinal).DefaultIfEmpty("none"))}");
                var images = await context.BaseItemImageInfos.AsNoTracking().Where(p => known.Contains(p.ItemId)).ToListAsync(token);
                recorder.Note($"images: {string.Join(", ", images.Select(p => $"{Label(p.ItemId)} {p.ImageType} {p.Path} {p.Width}x{p.Height} {p.DateModified:yyyy-MM-dd}").Order(StringComparer.Ordinal).DefaultIfEmpty("none"))}");
                var values = await context.ItemValuesMap.AsNoTracking().Include(m => m.ItemValue).Where(m => known.Contains(m.ItemId)).ToListAsync(token);
                recorder.Note($"item values: {string.Join(", ", values.Select(m => $"{Label(m.ItemId)} {m.ItemValue.Type} {m.ItemValue.Value} ({m.ItemValue.CleanValue})").Order(StringComparer.Ordinal).DefaultIfEmpty("none"))}");
                var userData = await context.UserData.AsNoTracking().Where(u => known.Contains(u.ItemId)).ToListAsync(token);
                recorder.Note($"user data: {string.Join(", ", userData.Select(u => $"{Label(u.ItemId)} of {(u.UserId.Equals(admin) ? "the administrator" : "another user")}: key {u.CustomDataKey}, played {u.Played}, count {u.PlayCount}, favorite {u.IsFavorite}, position {u.PlaybackPositionTicks}, rating {u.Rating?.ToString(CultureInfo.InvariantCulture) ?? "none"}, last played {u.LastPlayedDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "never"}, audio {u.AudioStreamIndex?.ToString(CultureInfo.InvariantCulture) ?? "none"}, subtitle {u.SubtitleStreamIndex?.ToString(CultureInfo.InvariantCulture) ?? "none"}").Order(StringComparer.Ordinal).DefaultIfEmpty("none"))}");
                var streams = await context.MediaStreamInfos.AsNoTracking().Where(s => known.Contains(s.ItemId)).ToListAsync(token);
                recorder.Note($"streams: {string.Join(", ", streams.OrderBy(s => Label(s.ItemId), StringComparer.Ordinal).ThenBy(s => s.StreamIndex).Select(s => $"{Label(s.ItemId)} #{s.StreamIndex} {s.StreamType} {s.Codec ?? "no codec"} {s.Language ?? "no language"} {s.Width?.ToString(CultureInfo.InvariantCulture) ?? "-"}x{s.Height?.ToString(CultureInfo.InvariantCulture) ?? "-"} default {s.IsDefault} forced {s.IsForced} hearing impaired {s.IsHearingImpaired?.ToString() ?? "unknown"} dolby vision {s.DvProfile?.ToString(CultureInfo.InvariantCulture) ?? "none"}").DefaultIfEmpty("none"))}");
                var attachments = await context.AttachmentStreamInfos.AsNoTracking().Where(s => known.Contains(s.ItemId)).ToListAsync(token);
                recorder.Note($"attachments: {string.Join(", ", attachments.Select(a => $"{Label(a.ItemId)} #{a.Index} {a.Codec} {a.Filename} {a.MimeType}").Order(StringComparer.Ordinal).DefaultIfEmpty("none"))}");
                var people = await context.PeopleBaseItemMap.AsNoTracking().Include(m => m.People).Where(m => known.Contains(m.ItemId)).ToListAsync(token);
                recorder.Note($"people: {string.Join(", ", people.OrderBy(m => m.ListOrder).ThenBy(m => m.People.Name, StringComparer.Ordinal).Select(m => $"{Label(m.ItemId)} {m.People.Name} ({m.People.PersonType ?? "no type"}) as {m.Role ?? "no role"}, sort {m.SortOrder?.ToString(CultureInfo.InvariantCulture) ?? "none"}, list {m.ListOrder?.ToString(CultureInfo.InvariantCulture) ?? "none"}").DefaultIfEmpty("none"))}");
                var chapters = await context.Chapters.AsNoTracking().Where(c => known.Contains(c.ItemId)).ToListAsync(token);
                recorder.Note($"chapters: {string.Join(", ", chapters.OrderBy(c => c.ChapterIndex).Select(c => $"{Label(c.ItemId)} #{c.ChapterIndex} at {c.StartPositionTicks} {c.Name ?? "no name"} image {c.ImagePath ?? "none"}").DefaultIfEmpty("none"))}");
                var ancestors = await context.AncestorIds.AsNoTracking().Where(a => known.Contains(a.ItemId)).ToListAsync(token);
                recorder.Note($"ancestors: {string.Join(", ", ancestors.Select(a => $"{Label(a.ItemId)} under {Label(a.ParentItemId)}").Order(StringComparer.Ordinal).DefaultIfEmpty("none"))}");
            }

            recorder.Note($"old files: {string.Join(", ", new[] { "library.db", "library.db.old" }.Where(f => File.Exists(Path.Combine(dataPath, f))).DefaultIfEmpty("none"))}");
        }

        try
        {
            Migrate();
            await NoteAsync("after the migration with no library.db");

            var legacySql =
                $"""
                CREATE TABLE TypedBaseItems ({ItemColumns});
                INSERT INTO TypedBaseItems (guid, type, Name, Path, IsFolder, MediaType) VALUES ($folder, 'MediaBrowser.Controller.Entities.Folder', 'Legacy Folder', '/old/library', 1, NULL);
                INSERT INTO TypedBaseItems (guid, type, Name, Path, ParentId, TopParentId, IsFolder, ProductionYear, PremiereDate, Overview, Genres, Studios, Tags, ProviderIds, Images, UserDataKey, MediaType, CommunityRating, OfficialRating, RunTimeTicks, DateCreated, LockedFields, TrailerTypes, ProductionLocations, ExtraType, IsVirtualItem)
                  VALUES ($movie, 'MediaBrowser.Controller.Entities.Movies.Movie', 'Legacy Movie', '/old/library/Legacy Movie.mkv', $folder, $folder, 0, 2001, '2001-02-03 00:00:00', 'An old film.', 'Drama|Comedy', 'Old Studio', 'kept|old', 'Imdb=tt0000001|Tmdb=42|Broken', $images, 'legacy-movie-key', 'Video', 7.5, 'PG-13', 72000000000, '2019-01-01 10:00:00', $locked, 'LocalTrailer|ComingSoonToTheaters', 'Sweden|Norway', 'NotAType', 0);
                INSERT INTO TypedBaseItems (guid, type, Name, Path, ParentId, IsFolder, Artists, AlbumArtists, Album, LUFS, NormalizationGain, MediaType, IsVirtualItem, ExtraType)
                  VALUES ($song, 'MediaBrowser.Controller.Entities.Audio.Audio', 'Legacy Song', '/old/library/song.flac', $folder, 0, 'Singer|Band', 'Band', 'Old Album', -14.5, -2.25, 'Audio', 1, 'ThemeSong');
                INSERT INTO TypedBaseItems (guid, type, Name, ParentId, IsFolder) VALUES ($orphan, 'MediaBrowser.Controller.Entities.TV.Episode', 'Orphan Episode', $missing, 0);
                INSERT INTO TypedBaseItems (guid, type, Name, ParentId, IsFolder) VALUES ($loopone, 'MediaBrowser.Controller.Entities.Folder', 'Loop One', $looptwo, 1);
                INSERT INTO TypedBaseItems (guid, type, Name, ParentId, IsFolder) VALUES ($looptwo, 'MediaBrowser.Controller.Entities.Folder', 'Loop Two', $loopone, 1);
                CREATE TABLE ItemValues (ItemId, Type, Value, CleanValue);
                INSERT INTO ItemValues VALUES ($movie, 2, 'Drama', 'drama');
                INSERT INTO ItemValues VALUES ($movie, 2, 'Drama', 'drama');
                INSERT INTO ItemValues VALUES ($movie, 3, 'Old Studio', 'old studio');
                INSERT INTO ItemValues VALUES ($movie, 6, 'Inherited', 'inherited');
                INSERT INTO ItemValues VALUES ($song, 0, 'Singer', 'singer');
                INSERT INTO ItemValues VALUES ($orphan, 2, 'Lost', 'lost');
                CREATE TABLE UserDatas (key, userId, rating, played, playCount, isFavorite, playbackPositionTicks, lastPlayedDate, AudioStreamIndex, SubtitleStreamIndex);
                INSERT INTO UserDatas VALUES ('legacy-movie-key', $admin, 8.5, 1, 3, 1, 12345, '2020-04-05 06:07:08', 1, 2);
                INSERT INTO UserDatas VALUES ('legacy-movie-key', 999, NULL, 0, 0, 0, 0, NULL, NULL, NULL);
                INSERT INTO UserDatas VALUES ('legacy-movie-key', 999, NULL, 1, 1, 0, 0, NULL, NULL, NULL);
                INSERT INTO UserDatas VALUES ('nobody-has-this-key', $admin, NULL, 1, 1, 0, 0, NULL, NULL, NULL);
                CREATE TABLE MediaStreams ({StreamColumns});
                INSERT INTO MediaStreams (ItemId, StreamIndex, StreamType, IsInterlaced, Codec, Language, Width, Height, IsDefault, IsForced, IsExternal, AverageFrameRate, BitDepth, IsAvc, DvProfile, IsHearingImpaired, ColorTransfer)
                  VALUES ($movie, 0, 'Video', 0, 'h264', NULL, 1920, 1080, 1, 0, 0, 23.976, 8, 1, 5, NULL, 'smpte2084');
                INSERT INTO MediaStreams (ItemId, StreamIndex, StreamType, IsInterlaced, Codec, Language, Channels, SampleRate, ChannelLayout, IsDefault, IsForced, IsExternal, IsHearingImpaired)
                  VALUES ($movie, 1, 'Audio', 0, 'aac', 'eng', 2, 48000, 'stereo', 1, 0, 0, 0);
                INSERT INTO MediaStreams (ItemId, StreamIndex, StreamType, IsInterlaced, Codec, Language, Title, IsDefault, IsForced, IsExternal, IsHearingImpaired)
                  VALUES ($movie, 2, 'Subtitle', 0, 'subrip', 'swe', 'Swedish', 0, 1, 0, 1);
                INSERT INTO MediaStreams (ItemId, StreamIndex, StreamType, IsInterlaced, IsDefault, IsForced, IsExternal) VALUES ($orphan, 0, 'Video', 0, 0, 0, 0);
                CREATE TABLE mediaattachments (ItemId, AttachmentIndex, Codec, CodecTag, Comment, filename, MIMEType);
                INSERT INTO mediaattachments VALUES ($movie, 3, 'ttf', 'tag', 'a font', 'font.ttf', 'font/ttf');
                INSERT INTO mediaattachments VALUES ($orphan, 0, 'ttf', NULL, NULL, 'lost.ttf', NULL);
                CREATE TABLE People (ItemId, Name, Role, PersonType, SortOrder, ListOrder);
                INSERT INTO People VALUES ($movie, 'Ann Old', 'Hero', 'Actor', 1, 0);
                INSERT INTO People VALUES ($movie, 'Bo Old', NULL, 'Director', NULL, 1);
                INSERT INTO People VALUES ($song, 'Ann Old', 'Singer', 'Actor', NULL, 0);
                INSERT INTO People VALUES ($orphan, 'Lost Person', NULL, 'Actor', NULL, 0);
                CREATE TABLE Chapters2 (ItemId, StartPositionTicks, Name, ImagePath, ImageDateModified, ChapterIndex);
                INSERT INTO Chapters2 VALUES ($movie, 0, 'Opening', '/old/chapters/0.jpg', '2020-01-01 00:00:00', 0);
                INSERT INTO Chapters2 VALUES ($movie, 6000000000, NULL, NULL, NULL, 1);
                INSERT INTO Chapters2 VALUES ($orphan, 0, 'Lost', NULL, NULL, 0);
                CREATE TABLE AncestorIds (ItemId, AncestorId, AncestorIdText);
                INSERT INTO AncestorIds VALUES ($movie, $folder, 'folder');
                INSERT INTO AncestorIds VALUES ($song, $folder, 'folder');
                INSERT INTO AncestorIds VALUES ($orphan, $missing, 'missing');
                """;

            await WriteAsync(legacySql, "Name|NotAField");
            try
            {
                Migrate();
                recorder.Note("the migration with an unknown locked field finished");
            }
            catch (TargetInvocationException e) when (e.InnerException is not null)
            {
                recorder.Note($"the migration with an unknown locked field throws {e.InnerException.GetType().Name}: {e.InnerException.Message}");
            }

            await NoteAsync("after the migration with an unknown locked field");

            // The failed run leaves its read-only connection in the pool; let it go before the file is replaced.
            SqliteConnection.ClearAllPools();
            File.Delete(oldDb);
            await WriteAsync(legacySql, "Name|Overview");
            Migrate();
            await NoteAsync("after the migration with a library.db");
        }
        finally
        {
            flag.SetValue(null, flagBefore);
        }

        recorder.Verify(Suite, "flow-library-db-migration");
    }
}
