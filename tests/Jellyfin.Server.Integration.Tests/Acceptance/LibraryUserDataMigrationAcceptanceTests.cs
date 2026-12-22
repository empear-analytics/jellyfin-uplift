using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations;
using Jellyfin.Server.Implementations.Item;
using Jellyfin.Server.Migrations.Routines;
using MediaBrowser.Controller;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// The migration that keeps the user data an older server held for items it no longer had, read
/// from the library database it left behind: run first with no such database, then with one
/// holding user data for items it no longer had (one stored twice, one with its last play as a
/// Unix time, one with nothing but a key), user data for an item it still had, and user data of
/// a user that no longer exists; with the placeholder item those rows are kept under removed
/// first; then with the key stored twice taken out of the old database; then again. Recorded:
/// what each run reports and the user data
/// kept under the placeholder item.
/// </summary>
/// <remarks>
/// The routine is internal to the server, so it is found by name and run, as in
/// <see cref="MergeDuplicatePeopleAcceptanceTests"/>, in a scope of the server's container; the
/// old library database is written with the tables and columns the migration reads.
/// </remarks>
public sealed class LibraryUserDataMigrationAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "LibraryUserDataMigration";

    private readonly AcceptanceApplicationFactory _factory;

    public LibraryUserDataMigrationAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task LibraryUserDataMigration_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var admin = Guid.Parse(JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>());
        var dbFactory = _factory.Services.GetRequiredService<IDbContextFactory<JellyfinDbContext>>();
        var oldDatabase = Path.Combine(_factory.Services.GetRequiredService<IServerApplicationPaths>().DataPath, "library.db.old");

        var type = typeof(MergeDuplicatePeople).Assembly.GetType("Jellyfin.Server.Migrations.Routines.MigrateLibraryUserData", true)!;
        async Task<string> MigrateAsync()
        {
            var scope = _factory.Services.CreateAsyncScope();
            await using (scope)
            {
                var routine = ActivatorUtilities.CreateInstance(scope.ServiceProvider, type);
                try
                {
                    await (Task)type.GetMethod("PerformAsync")!.Invoke(routine, [token])!;
                    return "completed";
                }
                catch (Exception ex) when (ex is DbUpdateException or InvalidOperationException)
                {
                    return $"failed with {ex.GetType().Name}";
                }
                catch (TargetInvocationException ex)
                {
                    return $"failed with {ex.InnerException!.GetType().Name}";
                }
            }
        }

        async Task NoteAsync(string title)
        {
            recorder.Note("-- " + title);
            var context = await dbFactory.CreateDbContextAsync(token);
            await using (context)
            {
                var placeholder = await context.BaseItems.AsNoTracking().Where(b => b.Id.Equals(BaseItemRepository.PlaceholderId)).Select(b => b.Type).FirstOrDefaultAsync(token);
                recorder.Note($"placeholder item: {placeholder ?? "not stored"}");
                var rows = await context.UserData.AsNoTracking().Where(u => u.ItemId.Equals(BaseItemRepository.PlaceholderId)).ToListAsync(token);
                foreach (var row in rows.OrderBy(r => r.CustomDataKey, StringComparer.Ordinal))
                {
                    recorder.Note($"{row.CustomDataKey}: user {(row.UserId.Equals(admin) ? "the administrator" : "another user")}, rating {row.Rating?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "none"}, played {row.Played}, plays {row.PlayCount}, favourite {row.IsFavorite}, position {row.PlaybackPositionTicks}, last played {row.LastPlayedDate?.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture) ?? "never"}, audio {row.AudioStreamIndex?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "none"}, subtitles {row.SubtitleStreamIndex?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "none"}, kept until {(row.RetentionDate is null ? "not set" : "set")}");
                }

                if (rows.Count == 0)
                {
                    recorder.Note("no user data under the placeholder item");
                }
            }
        }

        recorder.Note("migration without an old library database: " + await MigrateAsync());

        long internalId;
        var db = await dbFactory.CreateDbContextAsync(token);
        await using (db)
        {
            internalId = await db.Users.Where(u => u.Id.Equals(admin)).Select(u => u.InternalId).SingleAsync(token);
            await db.BaseItems.Where(b => b.Id.Equals(BaseItemRepository.PlaceholderId)).ExecuteDeleteAsync(token);
        }

        using (var connection = new SqliteConnection($"Data Source={oldDatabase};Pooling=False"))
        {
            await connection.OpenAsync(token);
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE TypedBaseItems (UserDataKey TEXT);
                CREATE TABLE UserDatas (key TEXT, userId INTEGER, rating REAL, played INTEGER, playCount INTEGER, isFavorite INTEGER, playbackPositionTicks INTEGER, lastPlayedDate, AudioStreamIndex INTEGER, SubtitleStreamIndex INTEGER);
                INSERT INTO TypedBaseItems VALUES ('still-in-library');
                INSERT INTO UserDatas VALUES ('still-in-library', $user, 9.0, 1, 4, 1, 0, '2023-02-03 20:15:00', 1, 2);
                INSERT INTO UserDatas VALUES ('removed-film', $user, 7.5, 1, 2, 1, 600000000, '2022-05-06 21:30:00', 1, 3);
                INSERT INTO UserDatas VALUES ('removed-twice', $user, NULL, 0, 1, 0, 1200000000, '2021-01-02 10:00:00', NULL, NULL);
                INSERT INTO UserDatas VALUES ('removed-twice', $user, NULL, 1, 5, 1, 0, '2021-03-04 11:00:00', NULL, NULL);
                INSERT INTO UserDatas VALUES ('removed-unix-time', $user, NULL, 1, 1, 0, 0, 1600000000, NULL, NULL);
                INSERT INTO UserDatas VALUES ('removed-bare', $user, NULL, 0, 0, 0, 0, NULL, NULL, NULL);
                INSERT INTO UserDatas VALUES ('removed-gone-user', 4242, NULL, 1, 1, 0, 0, NULL, NULL, NULL);
                INSERT INTO UserDatas VALUES ('removed-gone-user-again', 4242, NULL, 1, 1, 0, 0, NULL, NULL, NULL);
                """;
            command.Parameters.AddWithValue("$user", internalId);
            await command.ExecuteNonQueryAsync(token);
        }

        await NoteAsync("before the migration, with the placeholder item removed");

        recorder.Note("migration: " + await MigrateAsync());
        await NoteAsync("after the migration");

        using (var connection = new SqliteConnection($"Data Source={oldDatabase};Pooling=False"))
        {
            await connection.OpenAsync(token);
            using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM UserDatas WHERE key = 'removed-twice' AND playCount = 1;";
            await command.ExecuteNonQueryAsync(token);
        }

        recorder.Note("migration with the key stored twice removed from the old database: " + await MigrateAsync());
        await NoteAsync("after that migration");

        recorder.Note("migration run again: " + await MigrateAsync());
        await NoteAsync("after the migration is run again");

        recorder.Verify(Suite, "flow-library-user-data-migration");
    }
}
