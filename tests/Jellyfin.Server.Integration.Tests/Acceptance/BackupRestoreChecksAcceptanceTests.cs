using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Jellyfin.Server.Implementations.SystemBackupService;
using MediaBrowser.Controller;
using MediaBrowser.Controller.SystemBackupService;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Backups the server refuses to restore, or restores in part: copies of a backup it made itself,
/// one whose manifest names a newer server, one made by a newer backup format, one whose database
/// backup lacks the migration history, and one lacking the activity log's table and holding an
/// extra file among the item metadata. Recorded: what each restore answers, and the users and the
/// metadata file after the last.
/// </summary>
/// <remarks>
/// A class and a server of its own, as a restore replaces the server's database. The restores are
/// made through the backup service, as a restore over HTTP restarts the server.
/// </remarks>
public sealed class BackupRestoreChecksAcceptanceTests : IClassFixture<BackupRestoreChecksAcceptanceTests.RestoreChecksFactory>
{
    private const string Suite = "RestoreChecks";

    private readonly RestoreChecksFactory _factory;

    public BackupRestoreChecksAcceptanceTests(RestoreChecksFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task BackupRestoreChecks_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var service = _factory.Services.GetRequiredService<IBackupService>();
        var paths = _factory.Services.GetRequiredService<IServerApplicationPaths>();

        using (var created = await client.PostAsync(new Uri("/Users/New", UriKind.Relative), new StringContent(JsonSerializer.Serialize(new { Name = "Kept User" }), Encoding.UTF8, "application/json"), token))
        {
            recorder.Note($"a user made before the backup: {(int)created.StatusCode}");
        }

        using var backup = await client.PostAsync(new Uri("/Backup/Create", UriKind.Relative), new StringContent(JsonSerializer.Serialize(new { Metadata = true, Database = true }), Encoding.UTF8, "application/json"), token);
        var archive = JsonNode.Parse(await backup.Content.ReadAsStringAsync(token))!["Path"]!.GetValue<string>();
        recorder.Note($"backup made: {(int)backup.StatusCode}");

        // A copy of the backup, changed: its manifest edited, entries left out, entries added.
        string Variant(string name, Action<JsonObject> manifest, string[] leaveOut, Dictionary<string, string> add)
        {
            var target = Path.Combine(paths.BackupPath, name);
            using (var source = ZipFile.OpenRead(archive))
            using (var copy = ZipFile.Open(target, ZipArchiveMode.Create))
            {
                foreach (var entry in source.Entries)
                {
                    var entryName = entry.FullName.Replace('\\', '/');
                    if (leaveOut.Contains(entryName, StringComparer.Ordinal))
                    {
                        continue;
                    }

                    using var input = entry.Open();
                    using var output = copy.CreateEntry(entry.FullName).Open();
                    if (entryName == "manifest.json")
                    {
                        var json = JsonNode.Parse(input)!.AsObject();
                        manifest(json);
                        output.Write(Encoding.UTF8.GetBytes(json.ToJsonString()));
                    }
                    else
                    {
                        input.CopyTo(output);
                    }
                }

                foreach (var (entryName, content) in add)
                {
                    using var output = copy.CreateEntry(entryName).Open();
                    output.Write(Encoding.UTF8.GetBytes(content));
                }
            }

            return target;
        }

        static void Set(JsonObject json, string key, string value)
        {
            var actual = json.Select(p => p.Key).First(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase));
            json[actual] = value;
        }

        var newerServer = Variant("newer-server.zip", m => Set(m, "ServerVersion", "99.0.0.0"), [], []);
        var newerFormat = Variant("newer-format.zip", m => Set(m, "BackupEngineVersion", "99.0.0.0"), [], []);
        var noHistory = Variant("no-history.zip", _ => { }, ["Database/HistoryRow.json"], []);
        var noActivity = Variant("no-activity-log.zip", _ => { }, ["Database/ActivityLogs.json"], new() { ["Data/metadata/restore-check/note.txt"] = "kept with the item metadata" });

        foreach (var path in new[] { newerServer, newerFormat, noHistory, noActivity })
        {
            try
            {
                await service.RestoreBackupAsync(path);
                recorder.Note($"restoring {Path.GetFileName(path)}: restored");
            }
            catch (Exception e)
            {
                recorder.Note($"restoring {Path.GetFileName(path)}: {e.GetType().Name}");
            }
        }

        var names = JsonNode.Parse(await client.GetStringAsync("/Users", token))!.AsArray()
            .Select(u => u!["Name"]!.GetValue<string>())
            .Order(StringComparer.Ordinal);
        // As JSON strings, which is how the recording masks the administrator's name.
        recorder.Note("users after the restores: " + string.Join(", ", names.Select(n => JsonSerializer.Serialize(n))));
        var note = Path.Combine(paths.InternalMetadataPath, "restore-check", "note.txt");
        recorder.Note($"the extra metadata file after the restores: {(File.Exists(note) ? await File.ReadAllTextAsync(note, token) : "not there")}");

        recorder.Verify(Suite, "flow-backup-restore-checks");
    }

#pragma warning disable CA1034 // Nested types should not be visible: the fixture belongs to this suite alone.
    /// <summary>
    /// The acceptance server of this suite alone, as its database is replaced.
    /// </summary>
    public sealed class RestoreChecksFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034
}
