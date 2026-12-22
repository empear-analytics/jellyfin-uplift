using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations;
using Jellyfin.Server.Migrations.Routines;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// The migration that restores the entries of playlists that lost all of them from their
/// playlist.xml, run on playlists left as an older server left them: one that lost every entry,
/// one that lost some, one that kept them all, one that lost every entry and whose file names a
/// file the library does not hold, one that lost every entry and whose file cannot be read, and
/// one that lost every entry and whose file lists none. The migration is run twice. Recorded:
/// each playlist's entries in the database, in order.
/// </summary>
/// <remarks>
/// The routine is internal to the server, so it is found by name and run, as in
/// <see cref="MergeDuplicatePeopleAcceptanceTests"/>, in a scope of the server's container; the
/// entries are removed from the database directly.
/// </remarks>
public sealed class RestorePlaylistChildrenAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "RestorePlaylistChildren";

    private readonly AcceptanceApplicationFactory _factory;

    public RestorePlaylistChildrenAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task RestorePlaylistChildren_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "restore-playlist-children-" + Path.GetFileName(_factory.Root));

        foreach (var name in new[] { "Alpha", "Bravo", "Charlie", "Delta" })
        {
            OfflineLibraries.Write(root, $"{name} (2020)/{name} (2020).mkv");
        }

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Restore Playlist Children", "movies", root);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var movies = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie&fields=Path", token))!["Items"]!.AsArray()
            .OfType<JsonObject>()
            .Where(m => m["Path"]!.GetValue<string>().StartsWith(root, StringComparison.Ordinal))
            .ToDictionary(m => Path.GetFileNameWithoutExtension(m["Path"]!.GetValue<string>()).Replace(" (2020)", string.Empty, StringComparison.Ordinal), m => (Id: Guid.Parse(m["Id"]!.GetValue<string>()), Path: m["Path"]!.GetValue<string>()), StringComparer.Ordinal);
        var names = movies.ToDictionary(m => m.Value.Id, m => m.Key);

        var lists = new (string Name, string[] Entries)[]
        {
            ("Lost All", ["Charlie", "Alpha", "Delta"]),
            ("Lost Some", ["Alpha", "Bravo", "Charlie"]),
            ("Kept All", ["Delta", "Bravo"]),
            ("Lost All, Names A Missing File", ["Bravo", "Alpha"]),
            ("Lost All, Unreadable File", ["Alpha"]),
            ("Lost All, File Lists None", ["Charlie"]),
        };
        var playlists = new Dictionary<string, (Guid Id, string Folder)>(StringComparer.Ordinal);
        foreach (var (name, entries) in lists)
        {
            var body = JsonSerializer.Serialize(new { Name = name, Ids = entries.Select(e => movies[e].Id).ToArray(), UserId = user, MediaType = "Video" });
            using var created = await client.PostAsync(new Uri("/Playlists", UriKind.Relative), new StringContent(body, Encoding.UTF8, "application/json"), token);
            var id = JsonNode.Parse(await created.Content.ReadAsStringAsync(token))!["Id"]!.GetValue<string>();
            var folder = JsonNode.Parse(await client.GetStringAsync($"/Items/{id}?userId={user}&fields=Path", token))!["Path"]!.GetValue<string>();
            playlists[name] = (Guid.Parse(id), folder);
            recorder.Note($"{name}: made with [{string.Join(", ", entries)}]: {(int)created.StatusCode}");
        }

        // Let the refreshes that making them queued end, so none of them rewrites a file below.
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
        foreach (var (name, (_, folder)) in playlists)
        {
            var xml = Path.Combine(folder, "playlist.xml");
            for (var i = 0; i < 100 && !(File.Exists(xml) && (await File.ReadAllTextAsync(xml, token)).Contains("<PlaylistItem>", StringComparison.Ordinal)); i++)
            {
                await Task.Delay(100, token);
            }
        }

        var dbFactory = _factory.Services.GetRequiredService<IDbContextFactory<JellyfinDbContext>>();

        async Task NoteAsync(string title)
        {
            recorder.Note("-- " + title);
            var context = await dbFactory.CreateDbContextAsync(token);
            await using (context)
            {
                foreach (var (name, _) in lists)
                {
                    var id = playlists[name].Id;
                    var rows = await context.LinkedChildren.Where(l => l.ParentId.Equals(id)).OrderBy(l => l.SortOrder).Select(l => new { l.ChildId, l.ChildType, l.SortOrder }).ToListAsync(token);
                    recorder.Note($"{name}: [{string.Join(", ", rows.Select(r => $"{(names.TryGetValue(r.ChildId, out var n) ? n : "an unknown item")} ({r.ChildType}, {r.SortOrder})"))}]");
                }
            }
        }

        await NoteAsync("as made");

        var db = await dbFactory.CreateDbContextAsync(token);
        await using (db)
        {
            foreach (var name in new[] { "Lost All", "Lost All, Names A Missing File", "Lost All, Unreadable File", "Lost All, File Lists None" })
            {
                var id = playlists[name].Id;
                await db.LinkedChildren.Where(l => l.ParentId.Equals(id)).ExecuteDeleteAsync(token);
            }

            var some = playlists["Lost Some"].Id;
            var bravo = movies["Bravo"].Id;
            await db.LinkedChildren.Where(l => l.ParentId.Equals(some) && l.ChildId.Equals(bravo)).ExecuteDeleteAsync(token);
        }

        var missing = Path.Combine(playlists["Lost All, Names A Missing File"].Folder, "playlist.xml");
        var text = await File.ReadAllTextAsync(missing, token);
        var gone = SecurityElement.Escape(Path.Combine(root, "Gone (2019)", "Gone (2019).mkv"));
        var firstEntry = text.IndexOf("<PlaylistItem>", StringComparison.Ordinal);
        await File.WriteAllTextAsync(missing, text.Insert(firstEntry, $"<PlaylistItem><Path>{gone}</Path></PlaylistItem>"), token);
        await File.WriteAllTextAsync(Path.Combine(playlists["Lost All, Unreadable File"].Folder, "playlist.xml"), "<Item><PlaylistItems><PlaylistItem><Path>unterminated", token);
        await File.WriteAllTextAsync(Path.Combine(playlists["Lost All, File Lists None"].Folder, "playlist.xml"), "<Item><PlaylistItems><PlaylistItem><Path>  </Path></PlaylistItem></PlaylistItems></Item>", token);

        await NoteAsync("as an older server left them");

        void Migrate()
        {
            var type = typeof(MergeDuplicatePeople).Assembly.GetType("Jellyfin.Server.Migrations.Routines.RestorePlaylistChildrenFromMetadata", true)!;
            using var scope = _factory.Services.CreateScope();
            var routine = ActivatorUtilities.CreateInstance(scope.ServiceProvider, type);
            type.GetMethod("Perform")!.Invoke(routine, null);
        }

        Migrate();
        await NoteAsync("after the migration");

        Migrate();
        await NoteAsync("after the migration is run again");

        recorder.Verify(Suite, "flow-restore-playlist-children");
    }
}
