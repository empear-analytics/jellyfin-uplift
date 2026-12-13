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
/// The migration that moves the display preferences of an older server from its own database into
/// the server's database: run with no old database, then with one that has no preferences table,
/// then with one holding the full preferences of a user for one client (custom preferences that
/// become settings, home sections, landing pages of libraries, and other custom preferences),
/// the same preferences again, preferences with nothing set for another client, empty
/// preferences, and preferences of a user that does not exist. Recorded: the display preferences,
/// item display preferences and custom preferences moved, and which old files remain.
/// </summary>
/// <remarks>
/// As in <see cref="MergeDuplicatePeopleAcceptanceTests"/>, the routine is run in a scope of the
/// server's container; the old database is written with the table and columns it reads.
/// On Windows the last "old files" line reads displaypreferences.db, not displaypreferences.db.old: the migration's own
/// pooled connection still holds the old file when it renames it, so the rename fails and is
/// only logged.
/// </remarks>
public sealed class DisplayPreferencesMigrationAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "DisplayPreferencesMigration";

    private readonly AcceptanceApplicationFactory _factory;

    public DisplayPreferencesMigrationAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task DisplayPreferencesMigration_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var admin = Guid.Parse(JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>());
        var landing = Guid.Parse("b2b2b2b2-0000-4000-8000-000000000001");
        var dataPath = _factory.Services.GetRequiredService<IServerApplicationPaths>().DataPath;
        var oldDb = Path.Combine(dataPath, "displaypreferences.db");
        var dbFactory = _factory.Services.GetRequiredService<IDbContextFactory<JellyfinDbContext>>();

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
            command.Parameters.AddWithValue("$nobody", "c3c3c3c3-0000-4000-8000-000000000001");
            command.Parameters.AddWithValue(
                "$full",
                $$$"""
                {"ViewType":"Poster","SortBy":"DateCreated","IndexBy":"ProductionYear","RememberIndexing":true,"ShowBackdrop":false,"ShowSidebar":true,"ScrollDirection":"Vertical","SortOrder":"Descending","RememberSorting":true,
                 "CustomPrefs":{"chromecastVersion":"nightly","skipForwardLength":"15000","skipBackLength":"not a number","enableNextVideoInfoOverlay":"false","dashboardtheme":"dark","tvhome":"horizontal",
                  "homesection0":"latestmedia","homesection3":"not a section","landing-{{{landing:N}}}":"suggestions","landing-not-an-id":"favorites","favoriteTheme":"blue"}}
                """);
            command.Parameters.AddWithValue("$bare", """{"CustomPrefs":{}}""");
            await command.ExecuteNonQueryAsync(token);
        }

        void Migrate()
        {
            using var scope = _factory.Services.CreateScope();
            ActivatorUtilities.CreateInstance<MigrateDisplayPreferencesDb>(scope.ServiceProvider).Perform();
        }

        async Task NoteAsync(string title)
        {
            recorder.Note("-- " + title);
            var context = await dbFactory.CreateDbContextAsync(token);
            await using (context)
            {
                string Item(Guid id) => id.Equals(admin) ? "the user" : id.Equals(landing) ? "a library" : id.Equals(Guid.Empty) ? "every library" : "another item";
                var preferences = await context.DisplayPreferences.AsNoTracking().Include(d => d.HomeSections).Where(d => d.UserId.Equals(admin)).OrderBy(d => d.Client).ToListAsync(token);
                foreach (var p in preferences)
                {
                    var sections = string.Join(", ", p.HomeSections.OrderBy(h => h.Order).Select(h => h.Type));
                    recorder.Note($"display preferences of {Item(p.ItemId)} for {p.Client}: index by {p.IndexBy?.ToString() ?? "none"}, backdrop {p.ShowBackdrop}, sidebar {p.ShowSidebar}, scroll {p.ScrollDirection}, chromecast {p.ChromecastVersion}, skip forward {p.SkipForwardLength}, skip back {p.SkipBackwardLength}, next video overlay {p.EnableNextVideoInfoOverlay}, theme '{p.DashboardTheme}', tv home '{p.TvHome}', home sections [{sections}]");
                }

                var items = await context.ItemDisplayPreferences.AsNoTracking().Where(d => d.UserId.Equals(admin)).ToListAsync(token);
                foreach (var p in items.OrderBy(p => p.Client, StringComparer.Ordinal).ThenBy(p => Item(p.ItemId), StringComparer.Ordinal))
                {
                    recorder.Note($"item display preferences of {Item(p.ItemId)} for {p.Client}: sort by {p.SortBy}, order {p.SortOrder}, remember indexing {p.RememberIndexing}, remember sorting {p.RememberSorting}, view {p.ViewType}");
                }

                var custom = await context.CustomItemDisplayPreferences.AsNoTracking().Where(d => d.UserId.Equals(admin)).ToListAsync(token);
                foreach (var p in custom.OrderBy(p => p.Client, StringComparer.Ordinal).ThenBy(p => p.Key, StringComparer.Ordinal))
                {
                    recorder.Note($"custom preference of {Item(p.ItemId)} for {p.Client}: {p.Key} = {p.Value}");
                }

                if (preferences.Count + items.Count + custom.Count == 0)
                {
                    recorder.Note("no preferences of the user");
                }
            }

            recorder.Note($"old files: {string.Join(", ", new[] { "displaypreferences.db", "displaypreferences.db.old" }.Where(f => File.Exists(Path.Combine(dataPath, f))).DefaultIfEmpty("none"))}");
        }

        Migrate();
        await NoteAsync("after the migration with no old database");

        await WriteAsync("CREATE TABLE Unrelated (Id INTEGER);");
        Migrate();
        await NoteAsync("after the migration with an old database without a preferences table");

        // The migration's own connection to the old file is pooled; let it go before the file is replaced.
        SqliteConnection.ClearAllPools();
        File.Delete(oldDb);

        await WriteAsync(
            """
            CREATE TABLE userdisplaypreferences (id TEXT, userId TEXT, client TEXT, data BLOB);
            INSERT INTO userdisplaypreferences VALUES ('home', $admin, 'Web Client', $full);
            INSERT INTO userdisplaypreferences VALUES ('home', $admin, 'Web Client', $bare);
            INSERT INTO userdisplaypreferences VALUES ('home', $admin, 'Other Client', $bare);
            INSERT INTO userdisplaypreferences VALUES ('home', $admin, 'Empty Client', 'null');
            INSERT INTO userdisplaypreferences VALUES ('home', $nobody, 'Web Client', $bare);
            """);
        Migrate();
        await NoteAsync("after the migration with an old database");

        recorder.Verify(Suite, "flow-display-preferences-migration");
    }
}
