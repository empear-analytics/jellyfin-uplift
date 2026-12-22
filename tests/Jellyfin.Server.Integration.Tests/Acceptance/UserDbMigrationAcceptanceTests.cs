using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Jellyfin.Data;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Server.Migrations.Routines;
using MediaBrowser.Controller;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Serialization;
using MediaBrowser.Model.Users;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// The migration that moves the users of an older server from its own database, with their
/// configuration and policy files, into the server's database: run with no old database, then
/// with one that has no user table, then with one holding the administrator with configuration
/// and policy files, a user with neither file but a profile image, a user whose policy sets a
/// lockout of zero attempts, blocked tags and an access schedule, and an entry with no user; then
/// once more without the policy files. Recorded: what each run does, the users the server's
/// database holds after it, and which old files remain.
/// </summary>
/// <remarks>
/// As in <see cref="MergeDuplicatePeopleAcceptanceTests"/>, the routine is run in a scope of the
/// server's container. The migration replaces every user, so the administrator is in the old
/// database with its own id and password; the state is read from the database, as the server's
/// user cache is not refreshed by the migration. Pins current behaviour.
/// On Windows the last "old files" line reads users.db, not users.db.old: the migration's own
/// pooled connection still holds the old file when it renames it, so the rename fails and is
/// only logged.
/// </remarks>
public sealed class UserDbMigrationAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "UserDbMigration";

    private readonly AcceptanceApplicationFactory _factory;

    public UserDbMigrationAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task UserDbMigration_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var admin = Guid.Parse(JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>());
        var viewer = Guid.Parse("e5e5e5e5-0000-4000-8000-000000000001");
        var kid = Guid.Parse("e5e5e5e5-0000-4000-8000-000000000002");
        var paths = _factory.Services.GetRequiredService<IServerApplicationPaths>();
        var xml = _factory.Services.GetRequiredService<IXmlSerializer>();
        var oldDb = Path.Combine(paths.DataPath, "users.db");
        var dbFactory = _factory.Services.GetRequiredService<IDbContextFactory<JellyfinDbContext>>();

        User current;
        var context0 = await dbFactory.CreateDbContextAsync(token);
        await using (context0)
        {
            current = await context0.Users.AsNoTracking().SingleAsync(u => u.Id.Equals(admin), token);
        }

        static string When(DateTime? date) => date is null ? "never" : date.Value.Year < 2025 ? date.Value.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) : "during this test";

        string Label(Guid id) => id.Equals(admin) ? "the administrator" : id.Equals(viewer) ? "the viewer" : id.Equals(kid) ? "the kid" : "another user";

        async Task WriteAsync(string sql)
        {
            using var connection = new SqliteConnection($"Data Source={oldDb};Pooling=False");
            await connection.OpenAsync(token);
            using var command = connection.CreateCommand();

            // Only the constant statements of this test are passed in.
#pragma warning disable CA2100
            command.CommandText = sql;
#pragma warning restore CA2100
            command.Parameters.AddWithValue("$adminInternal", current.InternalId);
            command.Parameters.AddWithValue("$admin", admin.ToString("N"));
            command.Parameters.AddWithValue("$viewer", viewer.ToString("N"));
            command.Parameters.AddWithValue("$kid", kid.ToString("N"));
            command.Parameters.AddWithValue("$adminData", new JsonObject { ["Name"] = current.Username, ["Password"] = current.Password, ["LastLoginDate"] = "2020-02-03T04:05:06Z", ["ImageInfos"] = new JsonArray() }.ToJsonString());
            command.Parameters.AddWithValue("$viewerData", """{"Name":"Old Viewer","Password":null,"LastActivityDate":"2020-03-04T05:06:07Z","ImageInfos":[{"Path":"/old/profile/viewer.png","DateModified":"2020-01-01T00:00:00Z"}]}""");
            command.Parameters.AddWithValue("$kidData", """{"Name":"Old Kid","Password":null,"ImageInfos":[]}""");
            await command.ExecuteNonQueryAsync(token);
        }

        void Migrate()
        {
            using var scope = _factory.Services.CreateScope();
            ActivatorUtilities.CreateInstance<MigrateUserDb>(scope.ServiceProvider).Perform();
        }

        async Task NoteAsync(string title)
        {
            recorder.Note("-- " + title);
            var context = await dbFactory.CreateDbContextAsync(token);
            await using (context)
            {
                var users = await context.Users.AsNoTracking()
                    .Include(u => u.Permissions).Include(u => u.Preferences).Include(u => u.AccessSchedules).Include(u => u.ProfileImage)
                    .OrderBy(u => u.InternalId).ToListAsync(token);
                foreach (var u in users)
                {
                    var internalId = u.Id.Equals(admin) ? (u.InternalId == current.InternalId ? "kept" : "changed") : u.InternalId.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    recorder.Note($"{Label(u.Id)} {(u.Id.Equals(admin) ? (u.Username == current.Username ? "with its own name" : "renamed") : u.Username)}: internal id {internalId}, authentication {u.AuthenticationProviderId.Split('.')[^1]}, password reset {u.PasswordResetProviderId.Split('.')[^1]}, password {(u.Password is null ? "none" : u.Password == current.Password ? "the old one" : "another")}, last login {When(u.LastLoginDate)}, last activity {When(u.LastActivityDate)}");
                    recorder.Note($"  administrator {u.HasPermission(PermissionKind.IsAdministrator)}, hidden {u.HasPermission(PermissionKind.IsHidden)}, disabled {u.HasPermission(PermissionKind.IsDisabled)}, remote access {u.HasPermission(PermissionKind.EnableRemoteAccess)}, all folders {u.HasPermission(PermissionKind.EnableAllFolders)}, deletion {u.HasPermission(PermissionKind.EnableContentDeletion)}, max parental rating {u.MaxParentalRatingScore?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "none"}, lockout after {u.LoginAttemptsBeforeLockout?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "never"}, bitrate limit {u.RemoteClientBitrateLimit?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "none"}");
                    recorder.Note($"  subtitles {u.SubtitleMode}, audio language {u.AudioLanguagePreference ?? "none"}, subtitle language {u.SubtitleLanguagePreference ?? "none"}, hide played in latest {u.HidePlayedInLatest}, next episode auto play {u.EnableNextEpisodeAutoPlay}, ordered views [{string.Join(", ", u.GetPreference(PreferenceKind.OrderedViews))}], blocked tags [{string.Join(", ", u.GetPreference(PreferenceKind.BlockedTags))}], latest excludes [{string.Join(", ", u.GetPreference(PreferenceKind.LatestItemExcludes))}]");
                    recorder.Note($"  access schedules [{string.Join(", ", u.AccessSchedules.OrderBy(s => s.DayOfWeek).Select(s => $"{s.DayOfWeek} {s.StartHour}-{s.EndHour}"))}], profile image {(u.ProfileImage is null ? "none" : Path.GetFileName(u.ProfileImage.Path) + " modified " + u.ProfileImage.LastModified.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture))}");
                }
            }

            recorder.Note($"old files: {string.Join(", ", new[] { "users.db", "users.db.old" }.Where(f => File.Exists(Path.Combine(paths.DataPath, f))).DefaultIfEmpty("none"))}");
        }

        Migrate();
        await NoteAsync("after the migration with no old database");

        await WriteAsync("CREATE TABLE Unrelated (Id INTEGER);");
        Migrate();
        await NoteAsync("after the migration with an old database without a user table");

        // The migration's own connection to the old file is pooled; let it go before the file is replaced.
        SqliteConnection.ClearAllPools();
        File.Delete(oldDb);

        var adminDir = Path.Combine(paths.UserConfigurationDirectoryPath, current.Username);
        Directory.CreateDirectory(adminDir);
        xml.SerializeToFile(
            new UserConfiguration { SubtitleMode = Jellyfin.Database.Implementations.Enums.SubtitlePlaybackMode.Always, AudioLanguagePreference = "swe", SubtitleLanguagePreference = "eng", HidePlayedInLatest = false, EnableNextEpisodeAutoPlay = false, OrderedViews = [Guid.Parse("f6f6f6f6-0000-4000-8000-000000000001"), Guid.Parse("f6f6f6f6-0000-4000-8000-000000000002")], LatestItemsExcludes = [Guid.Parse("f6f6f6f6-0000-4000-8000-000000000003")] },
            Path.Combine(adminDir, "config.xml"));
        await File.WriteAllTextAsync(
            Path.Combine(adminDir, "policy.xml"),
            """
            <?xml version="1.0" encoding="utf-8"?>
            <UserPolicy xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xmlns:xsd="http://www.w3.org/2001/XMLSchema">
              <IsAdministrator>true</IsAdministrator>
              <EnableRemoteAccess>true</EnableRemoteAccess>
              <EnableAllFolders>true</EnableAllFolders>
              <EnableContentDeletion>true</EnableContentDeletion>
              <RemoteClientBitrateLimit>8000000</RemoteClientBitrateLimit>
              <AuthenticationProviderId>Emby.Server.Implementations.Library.DefaultAuthenticationProvider</AuthenticationProviderId>
              <PasswordResetProviderId>x</PasswordResetProviderId>
            </UserPolicy>
            """,
            token);

        var kidDir = Path.Combine(paths.UserConfigurationDirectoryPath, "Old Kid");
        Directory.CreateDirectory(kidDir);
        await File.WriteAllTextAsync(
            Path.Combine(kidDir, "policy.xml"),
            """
            <?xml version="1.0" encoding="utf-8"?>
            <UserPolicy xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xmlns:xsd="http://www.w3.org/2001/XMLSchema">
              <IsHidden>true</IsHidden>
              <EnableRemoteAccess>false</EnableRemoteAccess>
              <EnableAllFolders>false</EnableAllFolders>
              <LoginAttemptsBeforeLockout>0</LoginAttemptsBeforeLockout>
              <MaxParentalRating>10</MaxParentalRating>
              <BlockedTags><string>scary</string><string>loud</string></BlockedTags>
              <AccessSchedules><AccessSchedule><DayOfWeek>Saturday</DayOfWeek><StartHour>9</StartHour><EndHour>12.5</EndHour></AccessSchedule></AccessSchedules>
            </UserPolicy>
            """,
            token);

        await WriteAsync(
            """
            CREATE TABLE LocalUsersv2 (Id INTEGER PRIMARY KEY, guid TEXT, data BLOB);
            INSERT INTO LocalUsersv2 VALUES ($adminInternal, $admin, $adminData);
            INSERT INTO LocalUsersv2 VALUES (101, $viewer, $viewerData);
            INSERT INTO LocalUsersv2 VALUES (102, $kid, $kidData);
            INSERT INTO LocalUsersv2 VALUES (103, '00000000000000000000000000000000', 'null');
            """);
        try
        {
            Migrate();
            recorder.Note("the migration with policy files finished");
        }
        catch (InvalidOperationException e)
        {
            recorder.Note($"the migration with policy files throws {e.GetType().Name}: {e.Message}");
        }

        await NoteAsync("after the migration with an old database and policy files");

        File.Delete(Path.Combine(adminDir, "policy.xml"));
        File.Delete(Path.Combine(kidDir, "policy.xml"));
        Migrate();
        await NoteAsync("after the migration with an old database and no policy files");

        recorder.Verify(Suite, "flow-user-db-migration");
    }
}
