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
/// The migration that moves the access tokens and device options of an older server from its own
/// database into the server's database: run with no old database, then with one that has no token
/// table, then with one holding a token without a user, an active and an inactive token of the
/// administrator, a token of a user that does not exist, and device options (one without a device,
/// one device twice). Recorded: the API keys, devices and device options moved, which old files
/// remain, and what the server answers to each moved token.
/// </summary>
/// <remarks>
/// As in <see cref="MergeDuplicatePeopleAcceptanceTests"/>, the routine is run in a scope of the
/// server's container; the old database is written with the tables and columns it reads. Pins
/// current behaviour.
/// On Windows the last "old files" line reads authentication.db, not authentication.db.old: the migration's own
/// pooled connection still holds the old file when it renames it, so the rename fails and is
/// only logged.
/// </remarks>
public sealed class AuthenticationMigrationAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "AuthenticationMigration";

    private readonly AcceptanceApplicationFactory _factory;

    public AuthenticationMigrationAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task AuthenticationMigration_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var admin = Guid.Parse(JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>());
        var dataPath = _factory.Services.GetRequiredService<IServerApplicationPaths>().DataPath;
        var oldDb = Path.Combine(dataPath, "authentication.db");
        var dbFactory = _factory.Services.GetRequiredService<IDbContextFactory<JellyfinDbContext>>();
        var tokens = new (string Label, string Value)[]
        {
            ("the token without a user", "0ld0000000000000000000000000key1"),
            ("the active token of the administrator", "0ld0000000000000000000000000dev1"),
            ("the inactive token of the administrator", "0ld0000000000000000000000000dev2"),
            ("the token of a user that does not exist", "0ld0000000000000000000000000dev3"),
        };

        async Task WriteAsync(string sql)
        {
            using var connection = new SqliteConnection($"Data Source={oldDb};Pooling=False");
            await connection.OpenAsync(token);
            using var command = connection.CreateCommand();

            // Only the constant statements of this test are passed in.
#pragma warning disable CA2100
            command.CommandText = sql;
#pragma warning restore CA2100
            command.Parameters.AddWithValue("$admin", admin.ToString("D"));
            for (var i = 0; i < tokens.Length; i++)
            {
                command.Parameters.AddWithValue($"$t{i}", tokens[i].Value);
            }

            await command.ExecuteNonQueryAsync(token);
        }

        void Migrate()
        {
            using var scope = _factory.Services.CreateScope();
            ActivatorUtilities.CreateInstance<MigrateAuthenticationDb>(scope.ServiceProvider).Perform();
        }

        async Task NoteAsync(string title)
        {
            recorder.Note("-- " + title);
            var context = await dbFactory.CreateDbContextAsync(token);
            await using (context)
            {
                var values = tokens.Select(t => t.Value).ToArray();
                foreach (var key in await context.ApiKeys.AsNoTracking().Where(k => values.Contains(k.AccessToken)).ToListAsync(token))
                {
                    recorder.Note($"API key {key.Name}: for {tokens.First(t => t.Value == key.AccessToken).Label}, created {key.DateCreated:yyyy-MM-dd}, last active {key.DateLastActivity:yyyy-MM-dd}");
                }

                foreach (var device in (await context.Devices.AsNoTracking().Where(d => values.Contains(d.AccessToken)).ToListAsync(token)).OrderBy(d => d.DeviceId, StringComparer.Ordinal))
                {
                    recorder.Note($"device {device.DeviceId}: {device.DeviceName}, {device.AppName} {device.AppVersion}, user {(device.UserId.Equals(admin) ? "the administrator" : "another user")}, active {device.IsActive}, for {tokens.First(t => t.Value == device.AccessToken).Label}");
                }

                foreach (var options in (await context.DeviceOptions.AsNoTracking().Where(o => o.DeviceId.StartsWith("old-")).ToListAsync(token)).OrderBy(o => o.DeviceId, StringComparer.Ordinal))
                {
                    recorder.Note($"device options {options.DeviceId}: custom name {options.CustomName ?? "none"}");
                }
            }

            recorder.Note($"old files: {string.Join(", ", new[] { "authentication.db", "authentication.db.old" }.Where(f => File.Exists(Path.Combine(dataPath, f))).DefaultIfEmpty("none"))}");
        }

        Migrate();
        await NoteAsync("after the migration with no old database");

        await WriteAsync("CREATE TABLE Unrelated (Id INTEGER);");
        Migrate();
        await NoteAsync("after the migration with an old database without a token table");

        // The migration's own connection to the old file is pooled; let it go before the file is replaced.
        SqliteConnection.ClearAllPools();
        File.Delete(oldDb);

        await WriteAsync(
            """
            CREATE TABLE Tokens (Id INTEGER PRIMARY KEY, AccessToken TEXT, DeviceId TEXT, AppName TEXT, AppVersion TEXT, DeviceName TEXT, UserId TEXT, UserName TEXT, IsActive INTEGER, DateCreated TEXT, DateLastActivity TEXT);
            INSERT INTO Tokens VALUES (1, $t0, NULL, 'Old Integration', NULL, NULL, NULL, NULL, 1, '2019-03-04 12:00:00', '2020-05-06 12:00:00');
            INSERT INTO Tokens VALUES (2, $t1, 'old-phone', 'Old App', '1.2.3', 'Old Phone', $admin, 'admin', 1, '2019-03-05 12:00:00', 'not a date');
            INSERT INTO Tokens VALUES (3, $t2, 'old-tablet', 'Old App', '1.2.3', 'Old Tablet', $admin, 'admin', 0, '2019-03-06 12:00:00', '2020-05-07 12:00:00');
            INSERT INTO Tokens VALUES (4, $t3, 'old-gone', 'Old App', '1.2.3', 'Gone Device', 'd4d4d4d4-0000-4000-8000-000000000001', 'gone', 1, '2019-03-07 12:00:00', '2020-05-08 12:00:00');
            CREATE TABLE Devices (Id INTEGER PRIMARY KEY, CustomName TEXT, DeviceId TEXT);
            INSERT INTO Devices VALUES (1, 'Living Room Phone', 'old-phone');
            INSERT INTO Devices VALUES (2, 'Phone Again', 'old-phone');
            INSERT INTO Devices VALUES (3, NULL, 'old-tablet');
            INSERT INTO Devices VALUES (4, 'Nowhere', NULL);
            """);
        Migrate();
        await NoteAsync("after the migration with an old database");

        foreach (var (label, value) in tokens)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/System/Info");
            request.Headers.TryAddWithoutValidation("Authorization", $"MediaBrowser Token=\"{value}\"");
            using var anonymous = _factory.CreateClient();
            using var response = await anonymous.SendAsync(request, token);
            recorder.Note($"{label}: /System/Info answers {(int)response.StatusCode}");
        }

        recorder.Verify(Suite, "flow-authentication-migration");
    }
}
