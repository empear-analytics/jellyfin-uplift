using System;
using System.IO;
using System.Linq;
using System.Net.Http;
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
/// The migration that moves the activity log of an older server from its own database into the
/// server's database: run with no old activity log, then with one that has no activity table, then
/// with one holding entries with known and unknown severities, a user given by id, no user, a user
/// given by an old internal id that the old user database does not know, one it does know, and an
/// entry after that. Recorded: what each run leaves in the activity log and which old files remain.
/// </summary>
/// <remarks>
/// As in <see cref="MergeDuplicatePeopleAcceptanceTests"/>, the routine is run in a scope of the
/// server's container; the old databases are written with the tables and columns it reads.
/// On Windows the last "old files" line reads activitylog.db, not activitylog.db.old: the migration's own
/// pooled connection still holds the old file when it renames it, so the rename fails and is
/// only logged.
/// </remarks>
public sealed class ActivityLogMigrationAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "ActivityLogMigration";

    private readonly AcceptanceApplicationFactory _factory;

    public ActivityLogMigrationAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ActivityLogMigration_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var admin = Guid.Parse(JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>());
        var known = Guid.Parse("a1a1a1a1-0000-4000-8000-000000000001");
        var dataPath = _factory.Services.GetRequiredService<IServerApplicationPaths>().DataPath;
        var activityDb = Path.Combine(dataPath, "activitylog.db");
        var usersDb = Path.Combine(dataPath, "users.db");
        var dbFactory = _factory.Services.GetRequiredService<IDbContextFactory<JellyfinDbContext>>();

        async Task WriteAsync(string file, string sql)
        {
            using var connection = new SqliteConnection($"Data Source={file};Pooling=False");
            await connection.OpenAsync(token);
            using var command = connection.CreateCommand();
            // Only the constant statements of this test are passed in.
#pragma warning disable CA2100
            command.CommandText = sql;
#pragma warning restore CA2100
            command.Parameters.AddWithValue("$admin", admin.ToString("D"));
            command.Parameters.AddWithValue("$known", known.ToString("N"));
            await command.ExecuteNonQueryAsync(token);
        }

        void Migrate()
        {
            using var scope = _factory.Services.CreateScope();
            ActivatorUtilities.CreateInstance<MigrateActivityLogDb>(scope.ServiceProvider).Perform();
        }

        async Task NoteAsync(string title)
        {
            recorder.Note("-- " + title);
            var context = await dbFactory.CreateDbContextAsync(token);
            await using (context)
            {
                var entries = await context.ActivityLogs.AsNoTracking().Where(a => a.Type.StartsWith("Legacy")).OrderBy(a => a.Id).ToListAsync(token);
                foreach (var entry in entries)
                {
                    var userLabel = entry.UserId.Equals(admin) ? "the administrator" : entry.UserId.Equals(known) ? "the user the old user database knows" : entry.UserId.Equals(Guid.Empty) ? "no user" : "another user";
                    recorder.Note($"{entry.Name}: type {entry.Type}, user {userLabel}, severity {entry.LogSeverity}, overview {entry.Overview ?? "none"}, short overview {entry.ShortOverview ?? "none"}, item {entry.ItemId ?? "none"}, created {entry.DateCreated:yyyy-MM-dd}");
                }

                if (entries.Count == 0)
                {
                    recorder.Note("no entries from the old activity log");
                }
            }

            recorder.Note($"old files: {string.Join(", ", new[] { "activitylog.db", "activitylog.db.old" }.Where(f => File.Exists(Path.Combine(dataPath, f))).DefaultIfEmpty("none"))}");
        }

        Migrate();
        await NoteAsync("after the migration with no old activity log");

        await WriteAsync(activityDb, "CREATE TABLE Unrelated (Id INTEGER);");
        Migrate();
        await NoteAsync("after the migration with an old activity log without an activity table");

        // The migration's own connection to the old file is pooled; let it go before the file is replaced.
        SqliteConnection.ClearAllPools();
        File.Delete(activityDb);

        await WriteAsync(usersDb, "CREATE TABLE LocalUsersv2 (Id INTEGER, guid TEXT); INSERT INTO LocalUsersv2 VALUES (5, $known);");
        await WriteAsync(
            activityDb,
            """
            CREATE TABLE ActivityLog (Id INTEGER PRIMARY KEY, Name TEXT, Overview TEXT, ShortOverview TEXT, Type TEXT, ItemId TEXT, UserId TEXT, DateCreated DATETIME, LogSeverity TEXT);
            INSERT INTO ActivityLog VALUES (1, 'Signed in', 'Signed in from the living room', 'Living room', 'LegacySession', NULL, $admin, '2020-01-02 12:00:00', 'Info');
            INSERT INTO ActivityLog VALUES (2, 'Library scanned', NULL, NULL, 'LegacyTask', 'abc123', NULL, '2020-01-03 12:00:00', 'Warn');
            INSERT INTO ActivityLog VALUES (3, 'Strange level', NULL, NULL, 'LegacyTask', NULL, NULL, '2020-01-04 12:00:00', 'Loud');
            INSERT INTO ActivityLog VALUES (4, 'Unknown old user', NULL, NULL, 'LegacySession', NULL, '7', '2020-01-05 12:00:00', 'Error');
            INSERT INTO ActivityLog VALUES (5, 'Known old user', NULL, NULL, 'LegacySession', NULL, '5', '2020-01-06 12:00:00', 'Critical');
            INSERT INTO ActivityLog VALUES (6, 'After the known old user', NULL, NULL, 'LegacySession', NULL, $admin, '2020-01-07 12:00:00', 'Debug');
            """);
        Migrate();
        await NoteAsync("after the migration with an old activity log");

        recorder.Verify(Suite, "flow-activity-log-migration");
    }
}
