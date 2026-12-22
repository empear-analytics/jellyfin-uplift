using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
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
/// Acceptance tests for backups: creating them with each set of options, listing them, reading
/// their manifests, refusing what is not a backup, and restoring one.
/// </summary>
/// <remarks>
/// A class of its own, as a restore replaces the server's database. Restoring over HTTP restarts
/// the server, which a test cannot survive, so the restore is asked of the backup service itself;
/// the requests after it show the server still answers with the restored data. Set
/// JELLYFIN_ACCEPTANCE_RECORD=1 to (re)record.
/// </remarks>
[TestCaseOrderer(typeof(OrdinalTestCaseOrderer))]
public sealed class BackupAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "Backups";

    private readonly AcceptanceApplicationFactory _factory;

    public BackupAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task A_CreateAndList_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var backups = _factory.Services.GetRequiredService<IServerApplicationPaths>().BackupPath;

        await recorder.SendAsync(HttpMethod.Get, "/Backup");
        var options = new object[]
        {
            new { },
            new { Metadata = true, Trickplay = true, Subtitles = true, Database = true },
            new { Database = false }
        };
        var names = new System.Collections.Generic.List<string>();
        foreach (var option in options)
        {
            // An archive is named after the second it was made in.
            await Task.Delay(1100, TestContext.Current.CancellationToken);
            var manifest = await recorder.SendAsync(HttpMethod.Post, "/Backup/Create", JsonSerializer.Serialize(option));
            names.Add(Path.GetFileName(JsonNode.Parse(manifest)!["Path"]!.GetValue<string>()));
        }

        recorder.Note("-- entries of the full backup: " + string.Join(", ", Entries(Path.Combine(backups, names[1]))));
        await recorder.SendAsync(HttpMethod.Get, "/Backup", unordered: true);
        await recorder.SendAsync(HttpMethod.Get, $"/Backup/Manifest?path={names[0]}");
        await recorder.SendAsync(HttpMethod.Get, $"/Backup/Manifest?path=..%2F..%2F{names[0]}");

        recorder.Note("-- what is not a backup");
        await File.WriteAllTextAsync(Path.Combine(backups, "not-a-zip.zip"), "plain text", TestContext.Current.CancellationToken);
        var zip = await ZipFile.OpenAsync(Path.Combine(backups, "no-manifest.zip"), ZipArchiveMode.Create, TestContext.Current.CancellationToken);
        await using (zip)
        {
            zip.CreateEntry("readme.txt");
        }

        await recorder.SendAsync(HttpMethod.Get, "/Backup/Manifest?path=not-a-zip.zip");
        await recorder.SendAsync(HttpMethod.Get, "/Backup/Manifest?path=no-manifest.zip");
        await recorder.SendAsync(HttpMethod.Get, "/Backup/Manifest?path=nosuch.zip");
        await recorder.SendAsync(HttpMethod.Get, "/Backup", unordered: true);
        await recorder.SendAsync(HttpMethod.Post, "/Backup/Restore", JsonSerializer.Serialize(new { ArchiveFileName = "nosuch.zip" }));

        recorder.Verify(Suite, "flow-create-and-list");
    }

    [Fact]
    public async Task B_Restore_MatchesRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var service = _factory.Services.GetRequiredService<IBackupService>();
        var backups = _factory.Services.GetRequiredService<IServerApplicationPaths>().BackupPath;

        recorder.Note("-- a user made before the backup, and one after it");
        var before = JsonNode.Parse(await recorder.SendAsync(HttpMethod.Post, "/Users/New", JsonSerializer.Serialize(new { Name = "Before Backup" })))!["Id"]!.GetValue<string>();
        await Task.Delay(1100, TestContext.Current.CancellationToken);
        var archive = JsonNode.Parse(await recorder.SendAsync(HttpMethod.Post, "/Backup/Create", JsonSerializer.Serialize(new { Metadata = true, Database = true })))!["Path"]!.GetValue<string>();
        await recorder.SendAsync(HttpMethod.Post, "/Users/New", JsonSerializer.Serialize(new { Name = "After Backup" }));

        async Task Restore(string path)
        {
            try
            {
                await service.RestoreBackupAsync(path);
                recorder.Note($"-- restored {Path.GetFileName(path)}");
            }
            catch (Exception e)
            {
                recorder.Note($"-- restoring {Path.GetFileName(path)}: {e.GetType().Name}");
            }
        }

        await Restore(Path.Combine(backups, "nosuch.zip"));
        await Restore(Path.Combine(backups, "no-manifest.zip"));
        await Restore(archive);

        recorder.Note("-- the database holds the users of the backup");
        var names = JsonNode.Parse(await client.GetStringAsync("/Users", TestContext.Current.CancellationToken))!.AsArray()
            .Select(u => u!["Name"]!.GetValue<string>())
            .Order(StringComparer.Ordinal);
        // As JSON strings, which is how the recording masks the administrator's name.
        recorder.Note("-- users after the restore: " + string.Join(", ", names.Select(n => JsonSerializer.Serialize(n))));
        await recorder.SendAsync(HttpMethod.Get, $"/Users/{before}");
        await recorder.SendAsync(HttpMethod.Get, "/System/Info/Public");

        recorder.Verify(Suite, "flow-restore");
    }

    private static string[] Entries(string archive)
    {
        using var zip = ZipFile.OpenRead(archive);
        return [.. zip.Entries
            .Select(e => e.FullName.Replace('\\', '/'))
            .Select(e => e.StartsWith("Database/", StringComparison.Ordinal) || e.Contains('/', StringComparison.Ordinal) ? e[..(e.IndexOf('/', StringComparison.Ordinal) + 1)] + (e.StartsWith("Database/", StringComparison.Ordinal) ? e[9..] : "...") : e)
            .Distinct()
            .Order(StringComparer.Ordinal)];
    }
}
