using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations;
using Jellyfin.Server.Migrations.Routines;
using MediaBrowser.Controller;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// The migration that sets the modification date of the items the server keeps in its own
/// metadata folders (genres, studios, artists, people) to that of their folder, run on the
/// genres, studio and actors of a movie whose stored dates were left as an older server left
/// them, three of them with their folder set to a known date. The migration is run once as
/// configured by default (dates added follow the file creation time), and again after the dates
/// added are set not to follow it. Recorded: each item's modification date and date added.
/// </summary>
/// <remarks>
/// As in <see cref="MergeDuplicatePeopleAcceptanceTests"/>, the routine is run in a scope of the
/// server's container, and the dates are written to the database directly.
/// </remarks>
public sealed class InternalDatesMigrationAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "InternalDatesMigration";

    private readonly AcceptanceApplicationFactory _factory;

    public InternalDatesMigrationAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task InternalDatesMigration_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "internal-dates-" + Path.GetFileName(_factory.Root));

        OfflineLibraries.Write(root, "Dated Film (2020)/Dated Film (2020).mkv");
        OfflineLibraries.Write(
            root,
            "Dated Film (2020)/Dated Film (2020).nfo",
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<movie><title>Dated Film</title><genre>Folded Drama</genre><genre>Loose Comedy</genre><studio>Folded Studio</studio><actor><name>Folded Actor</name><role>Lead</role></actor><actor><name>Loose Actor</name><role>Friend</role></actor></movie>\n");
        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Internal Dates", "movies", root);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var names = new[] { "Folded Drama", "Loose Comedy", "Folded Studio", "Folded Actor", "Loose Actor" };
        var host = _factory.Services.GetRequiredService<IServerApplicationHost>();
        var dbFactory = _factory.Services.GetRequiredService<IDbContextFactory<JellyfinDbContext>>();
        var stale = new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var folderDate = new DateTime(2021, 6, 1, 12, 0, 0, DateTimeKind.Utc);
        var laterDate = new DateTime(2023, 9, 1, 8, 0, 0, DateTimeKind.Utc);

        Dictionary<string, (Guid Id, string Type, string? Path)> items;
        var context0 = await dbFactory.CreateDbContextAsync(token);
        await using (context0)
        {
            items = (await context0.BaseItems.AsNoTracking().Where(b => names.Contains(b.Name)).Select(b => new { b.Id, b.Name, b.Type, b.Path }).ToListAsync(token))
                .ToDictionary(b => b.Name!, b => (b.Id, b.Type.Split('.')[^1], b.Path), StringComparer.Ordinal);
        }

        void Fold(string name, DateTime when)
        {
            var folder = host.ExpandVirtualPath(items[name].Path!);
            Directory.CreateDirectory(folder);
            Directory.SetLastWriteTimeUtc(folder, when);
        }

        async Task AgeAsync()
        {
            var db = await dbFactory.CreateDbContextAsync(token);
            await using (db)
            {
                var ids = items.Values.Select(i => i.Id).ToArray();
                await db.BaseItems.Where(b => ids.Contains(b.Id)).ExecuteUpdateAsync(s => s.SetProperty(b => b.DateModified, stale).SetProperty(b => b.DateCreated, stale), token);
            }
        }

        async Task NoteAsync(string title)
        {
            recorder.Note("-- " + title);
            var context = await dbFactory.CreateDbContextAsync(token);
            await using (context)
            {
                foreach (var name in names)
                {
                    var (id, type, path) = items[name];
                    var row = await context.BaseItems.AsNoTracking().SingleAsync(b => b.Id.Equals(id), token);
                    string Describe(DateTime? value) => value is null ? "not set"
                        : value.Value == stale ? "as an older server left it"
                        : value.Value == DateTime.MinValue ? "the empty date (year 1)"
                        : value.Value == folderDate ? "its folder's date"
                        : value.Value == laterDate ? "its folder's later date"
                        : "another date";
                    var folder = path is null ? "no path" : Directory.Exists(host.ExpandVirtualPath(path)) ? "a folder" : "no folder";
                    recorder.Note($"{name} ({type}, {folder}): modified {Describe(row.DateModified)}, added {(row.DateCreated == stale ? "as an older server left it" : row.DateCreated == DateTime.MinValue ? "the empty date (year 1)" : "changed")}");
                }
            }
        }

        Fold("Folded Drama", folderDate);
        Fold("Folded Studio", folderDate);
        Fold("Folded Actor", folderDate);
        await AgeAsync();
        await NoteAsync("as an older server left them");

        void Migrate()
        {
            using var scope = _factory.Services.CreateScope();
            ActivatorUtilities.CreateInstance<RefreshInternalDateModified>(scope.ServiceProvider).Perform();
        }

        Migrate();
        await NoteAsync("after the migration");

        var metadata = JsonNode.Parse(await client.GetStringAsync("/System/Configuration/metadata", token))!.AsObject();
        metadata["UseFileCreationTimeForDateAdded"] = false;
        using (var content = new StringContent(metadata.ToJsonString(), Encoding.UTF8, "application/json"))
        using (var response = await client.PostAsync(new Uri("/System/Configuration/metadata", UriKind.Relative), content, token))
        {
            recorder.Note($"dates added set not to follow the file creation time: {(int)response.StatusCode}");
        }

        var readBack = JsonNode.Parse(await client.GetStringAsync("/System/Configuration/metadata", token))!;
        recorder.Note($"dates added follow the file creation time, as read back: {readBack["UseFileCreationTimeForDateAdded"]}");

        Fold("Folded Drama", laterDate);
        Fold("Folded Studio", laterDate);
        Fold("Folded Actor", laterDate);
        await AgeAsync();
        Migrate();
        await NoteAsync("after the migration with dates added not following the file creation time");

        metadata["UseFileCreationTimeForDateAdded"] = true;
        using (var content = new StringContent(metadata.ToJsonString(), Encoding.UTF8, "application/json"))
        using (await client.PostAsync(new Uri("/System/Configuration/metadata", UriKind.Relative), content, token))
        {
        }

        recorder.Verify(Suite, "flow-internal-dates-migration");
    }
}
