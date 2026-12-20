using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Emby.Server.Implementations.Serialization;
using Jellyfin.Database.Implementations;
using Jellyfin.Server.Configuration;
using Jellyfin.Server.Migrations;
using Jellyfin.Server.Migrations.Routines;
using Jellyfin.Server.Migrations.Stages;
using Jellyfin.Server.ServerSetupApp;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Configuration;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// The service that runs the migrations when the server starts, on a server that has been set up:
/// the first-run check as a media server and when seeding; with an empty migration history, as a
/// media server, when restoring an archive and when only migrating; with no history table; with an
/// old migrations.xml that lists nothing, one whose migrations are all recorded already, and one
/// whose migrations are not recorded; then the backups before a migration of the old library
/// database without a library.db, the migration and the clean-up afterwards; and a failing
/// compatibility check with a library.db and an older backup of it, the roll-back and the
/// clean-up. Recorded: what the service logs, what it throws, the history rows it puts back and
/// the files it leaves.
/// </summary>
/// <remarks>
/// The service and its startup logger are internal or generic over an internal type, so they are
/// made by reflection, with the server's container; the logger collects what is logged. The
/// history table is changed directly and put back afterwards, as are the files and the flag a
/// later migration reads. As the server does before it migrates, the database provider is given
/// the server's database factory. This class has a server of its own.
/// </remarks>
public sealed partial class MigrationServiceAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "MigrationService";

    private readonly AcceptanceApplicationFactory _factory;

    public MigrationServiceAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task MigrationService_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var paths = _factory.Services.GetRequiredService<IServerApplicationPaths>();
        var dataPath = paths.DataPath;
        var configPath = paths.ConfigurationDirectoryPath;
        var databasePath = Path.Combine(dataPath, "jellyfin.db");
        var oldDb = Path.Combine(dataPath, "library.db");
        var migrationsXml = Path.Combine(configPath, "migrations.xml");
        var backupFolder = Path.Combine(dataPath, "SQLiteBackups");
        var assembly = typeof(MergeDuplicatePeople).Assembly;
        var serviceType = assembly.GetType("Jellyfin.Server.Migrations.JellyfinMigrationService", true)!;
        var flag = assembly.GetType("Jellyfin.Server.Migrations.Routines.ReseedFolderFlag", true)!
            .GetProperty("RerunGuardFlag", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!;
        var flagBefore = flag.GetValue(null);
        var codeMigrations = assembly.GetTypes()
            .Select(t => t.GetCustomAttribute<JellyfinMigrationAttribute>())
            .OfType<JellyfinMigrationAttribute>()
            .ToArray();
        var wizardDone = _factory.Services.GetRequiredService<IServerConfigurationManager>().Configuration.IsStartupWizardCompleted;
        recorder.Note($"the server has been set up: {wizardDone}");

        string Scrub(string text)
            => KeyPattern().Replace(
                text.Replace(databasePath, "<data>/jellyfin.db", StringComparison.Ordinal)
                    .Replace(dataPath, "<data>", StringComparison.Ordinal)
                    .Replace(configPath, "<config>", StringComparison.Ordinal)
                    .Replace('\\', '/'),
                "<key>");

        async Task<List<(string Id, string Version)>> HistoryAsync()
        {
            using var connection = new SqliteConnection($"Data Source={databasePath};Pooling=False");
            await connection.OpenAsync(token);
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT MigrationId, ProductVersion FROM __EFMigrationsHistory";
            var rows = new List<(string, string)>();
            using var reader = await command.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token))
            {
                rows.Add((reader.GetString(0), reader.GetString(1)));
            }

            return rows;
        }

        async Task ExecuteAsync(string sql, params string[] ids)
        {
            using var connection = new SqliteConnection($"Data Source={databasePath};Pooling=False");
            await connection.OpenAsync(token);
            foreach (var id in ids.DefaultIfEmpty(string.Empty))
            {
                using var command = connection.CreateCommand();

                // Only the constant statements of this test are passed in.
#pragma warning disable CA2100
                command.CommandText = sql;
#pragma warning restore CA2100
                command.Parameters.AddWithValue("$id", id);
                await command.ExecuteNonQueryAsync(token);
            }
        }

        async Task RestoreHistoryAsync(List<(string Id, string Version)> rows)
        {
            using var connection = new SqliteConnection($"Data Source={databasePath};Pooling=False");
            await connection.OpenAsync(token);
            await using var transaction = await connection.BeginTransactionAsync(token);
            using (var delete = connection.CreateCommand())
            {
                delete.CommandText = "DELETE FROM __EFMigrationsHistory";
                await delete.ExecuteNonQueryAsync(token);
            }

            foreach (var (id, version) in rows)
            {
                using var insert = connection.CreateCommand();
                insert.CommandText = "INSERT INTO __EFMigrationsHistory (MigrationId, ProductVersion) VALUES ($id, $version)";
                insert.Parameters.AddWithValue("$id", id);
                insert.Parameters.AddWithValue("$version", version);
                await insert.ExecuteNonQueryAsync(token);
            }

            await transaction.CommitAsync(token);
        }

        string NameOf(string id) => codeMigrations.FirstOrDefault(a => id.EndsWith("_" + a.Name, StringComparison.Ordinal))?.Name ?? id;
        string IdOf(List<(string Id, string Version)> rows, string name) => rows.Single(r => r.Id.EndsWith("_" + name, StringComparison.Ordinal)).Id;

        (object Service, StartupLogTopic Topic, ILogger Logger) NewService()
        {
            var baseLogger = Activator.CreateInstance(typeof(Logger<>).MakeGenericType(serviceType), _factory.Services.GetRequiredService<ILoggerFactory>())!;
            var root = (IStartupLogger)Activator.CreateInstance(typeof(StartupLogger<>).MakeGenericType(serviceType), baseLogger)!;
            var group = (IStartupLogger)typeof(IStartupLogger).GetMethods()
                .Single(m => m.Name == nameof(IStartupLogger.BeginGroup) && m.IsGenericMethodDefinition)
                .MakeGenericMethod(serviceType)
                .Invoke(root, [(FormattableString)$"acceptance"])!;
            return (ActivatorUtilities.CreateInstance(_factory.Services, serviceType, group), group.Topic!, group);
        }

        void NoteLog(StartupLogTopic topic, int depth = 1)
        {
            foreach (var entry in topic.Children)
            {
                var kind = entry.Children.Count > 0 || entry.LogLevel == LogLevel.Trace ? "group" : entry.LogLevel.ToString();
                recorder.Note($"{new string(' ', depth * 2)}{kind}: {Scrub(entry.Content ?? string.Empty)}");
                NoteLog(entry, depth + 1);
            }

            if (depth == 1)
            {
                topic.Children.Clear();
            }
        }

        async Task<object?> CallAsync((object Service, StartupLogTopic Topic, ILogger Logger) service, string title, string method, params object[] arguments)
        {
            recorder.Note("-- " + title);
            object? result = null;
            try
            {
                var task = (Task)serviceType.GetMethod(method)!.Invoke(service.Service, arguments)!;
                await task;
                result = task.GetType().GetProperty("Result")?.GetValue(task);
                recorder.Note(result is bool done ? $"returns {done}" : "finishes");
            }
            catch (Exception e)
            {
                recorder.Note($"throws {e.GetType().Name}: {Scrub(e.Message)}");
            }

            NoteLog(service.Topic);
            return result;
        }

        Task CheckAsync(string title, StartupOptions options) => CallAsync(NewService(), title, "CheckFirstTimeRunOrMigration", paths, options);

        void NoteFiles()
        {
            var data = Directory.GetFiles(dataPath, "library.db*").Select(Path.GetFileName);
            var backups = Directory.Exists(backupFolder) ? Directory.GetFiles(backupFolder).Select(f => "SQLiteBackups/" + Path.GetFileName(f)) : [];
            var config = Directory.GetFiles(configPath, "migrations.xml*").Select(Path.GetFileName);
            recorder.Note($"files: {string.Join(", ", data.Concat(backups).Concat(config).Select(f => Scrub(f!)).Order(StringComparer.Ordinal).DefaultIfEmpty("none"))}");
        }

        void WriteMigrationsXml(params JellyfinMigrationAttribute[] applied)
        {
            var options = new MigrationOptions();
            options.Applied.AddRange(applied.Select(a => (a.Key!.Value, a.Name)));
            new MyXmlSerializer().SerializeToFile(options, migrationsXml);
        }

        async Task WriteOldDbAsync()
        {
            using var connection = new SqliteConnection($"Data Source={oldDb};Pooling=False");
            await connection.OpenAsync(token);
            using var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE TypedBaseItems (guid, type, Name); CREATE TABLE mediastreams (ItemId, StreamIndex);";
            await command.ExecuteNonQueryAsync(token);
        }

        var history = await HistoryAsync();
        var codeIds = history.Where(r => codeMigrations.Any(a => r.Id.EndsWith("_" + a.Name, StringComparison.Ordinal))).Select(r => r.Id).Order(StringComparer.Ordinal).ToArray();
        recorder.Note($"history rows: {codeIds.Length} of code migrations, {history.Count - codeIds.Length} of database migrations");
        var keyed = codeMigrations.Where(a => a.Key is not null && codeIds.Any(id => id.EndsWith("_" + a.Name, StringComparison.Ordinal)))
            .OrderBy(a => IdOf(history, a.Name), StringComparer.Ordinal)
            .First();
        recorder.Note($"the first code migration that an old migrations.xml can name: {keyed.Name}");

        try
        {
            await CheckAsync("the first-run check as a media server", new StartupOptions());
            await CheckAsync("the first-run check when seeding", new StartupOptions { StartupMode = StartupMode.SeedSystem });
            recorder.Note($"history rows afterwards: {((await HistoryAsync()).Count == history.Count ? "the same" : "changed")}");

            await ExecuteAsync("DELETE FROM __EFMigrationsHistory");
            await CheckAsync("the first-run check with an empty history, as a media server", new StartupOptions());
            await CheckAsync("the same when restoring an archive", new StartupOptions { RestoreArchive = "backup.zip" });
            await CheckAsync("the same when only migrating", new StartupOptions { StartupMode = StartupMode.MigrateSystem });
            await RestoreHistoryAsync(history);

            await ExecuteAsync("ALTER TABLE __EFMigrationsHistory RENAME TO __EFMigrationsHistorySaved");
            try
            {
                await CheckAsync("the first-run check with no history table", new StartupOptions());
            }
            finally
            {
                await ExecuteAsync("ALTER TABLE __EFMigrationsHistorySaved RENAME TO __EFMigrationsHistory");
            }

            WriteMigrationsXml();
            await CheckAsync("the first-run check with an old migrations.xml that lists nothing", new StartupOptions());
            NoteFiles();

            WriteMigrationsXml(keyed);
            await CheckAsync($"the first-run check with an old migrations.xml naming {keyed.Name}, which is recorded", new StartupOptions());
            NoteFiles();

            var removed = codeIds.Where(id => string.CompareOrdinal(id, IdOf(history, keyed.Name)) <= 0).ToArray();
            await ExecuteAsync("DELETE FROM __EFMigrationsHistory WHERE MigrationId = $id", removed);
            recorder.Note($"history rows removed: {string.Join(", ", removed.Select(NameOf))}");
            await CheckAsync($"the first-run check with an old migrations.xml naming {keyed.Name}, which is not recorded", new StartupOptions());
            var back = (await HistoryAsync()).Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
            recorder.Note($"history rows put back: {string.Join(", ", removed.Where(back.Contains).Select(NameOf).DefaultIfEmpty("none"))}; missing: {string.Join(", ", history.Select(r => r.Id).Where(id => !back.Contains(id)).Select(NameOf).DefaultIfEmpty("none"))}");
            NoteFiles();
            File.Delete(Path.Combine(configPath, "migrations.xml.backup"));
            File.Delete(migrationsXml);
            await RestoreHistoryAsync(history);

            // The server hands its database factory to the database provider before these steps; the test host does not.
            var provider = _factory.Services.GetRequiredService<IJellyfinDatabaseProvider>();
            recorder.Note($"the database provider has the server's database factory: {provider.DbContextFactory is not null}");
            provider.DbContextFactory ??= _factory.Services.GetRequiredService<IDbContextFactory<JellyfinDbContext>>();

            await ExecuteAsync("DELETE FROM __EFMigrationsHistory WHERE MigrationId = $id", IdOf(history, "MigrateLibraryDb"));
            var service = NewService();
            await CallAsync(service, "backups before the old library migration, with no library.db", "PrepareSystemForMigration", service.Logger);
            NoteFiles();
            using (var scope = _factory.Services.CreateScope())
            {
                await CallAsync(service, "the migrations of the last stage", "MigrateStepAsync", JellyfinMigrationStageTypes.AppInitialisation, scope.ServiceProvider);
            }

            await CallAsync(service, "the clean-up afterwards", "CleanupSystemAfterMigration", service.Logger);
            NoteFiles();
            recorder.Note($"history rows afterwards: {((await HistoryAsync()).Count == history.Count ? "the same number" : "a different number")}");

            await ExecuteAsync("DELETE FROM __EFMigrationsHistory WHERE MigrationId = $id", IdOf(history, "MigrateLibraryDbCompatibilityCheck"), IdOf(history, "MigrateLibraryDb"));
            await WriteOldDbAsync();
            var oldBytes = await File.ReadAllBytesAsync(oldDb, token);
            await File.WriteAllTextAsync(oldDb + ".bak1", "an older backup", token);
            service = NewService();
            await CallAsync(service, "backups before the old library migration, with a library.db and an older backup", "PrepareSystemForMigration", service.Logger);
            NoteFiles();
            using (var scope = _factory.Services.CreateScope())
            {
                await CallAsync(service, "the migrations of the last stage, whose compatibility check fails", "MigrateStepAsync", JellyfinMigrationStageTypes.AppInitialisation, scope.ServiceProvider);
            }

            NoteFiles();
            recorder.Note($"library.db is the one from before: {File.Exists(oldDb) && (await File.ReadAllBytesAsync(oldDb, token)).SequenceEqual(oldBytes)}");
            await CallAsync(service, "the clean-up afterwards", "CleanupSystemAfterMigration", service.Logger);
            NoteFiles();
            var idle = NewService();
            await CallAsync(idle, "the clean-up by a service that made no backups", "CleanupSystemAfterMigration", idle.Logger);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            foreach (var file in Directory.GetFiles(dataPath, "library.db*").Concat(Directory.GetFiles(configPath, "migrations.xml*")))
            {
                File.Delete(file);
            }

            if (Directory.Exists(backupFolder))
            {
                Directory.Delete(backupFolder, true);
            }

            await RestoreHistoryAsync(history);
            flag.SetValue(null, flagBefore);
        }

        var me = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token));
        recorder.Note($"the server answers afterwards: {me?["Id"] is not null}");
        recorder.Verify(Suite, "flow-migration-service");
    }

    [GeneratedRegex(@"(?<!\d)\d{14}(?!\d)(_\d+)?")]
    private static partial Regex KeyPattern();
}
