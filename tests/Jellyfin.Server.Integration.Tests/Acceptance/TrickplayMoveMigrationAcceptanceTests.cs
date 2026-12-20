using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Server.Migrations.Routines;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Trickplay;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// The migration that moves trickplay tiles from where older servers kept them to where the
/// server looks for them now, run on movies left as they left them: one with its tiles in the
/// oldest place (a folder named by width in the movie's metadata folder), one with them in the
/// later place (a folder named by width and tile grid there), one with tiles in both places, and
/// one with trickplay information but no tiles. The migration is run twice. Recorded: which
/// folders hold tiles, and which tiles.
/// </summary>
/// <remarks>
/// As in <see cref="MergeDuplicatePeopleAcceptanceTests"/>, the routine is run in a scope of the
/// server's container; the trickplay information is written to the database directly.
/// </remarks>
public sealed class TrickplayMoveMigrationAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "TrickplayMoveMigration";

    private readonly AcceptanceApplicationFactory _factory;

    public TrickplayMoveMigrationAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task TrickplayMoveMigration_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "trickplay-move-" + Path.GetFileName(_factory.Root));

        var names = new[] { "Oldest Place", "Later Place", "Both Places", "No Tiles" };
        foreach (var name in names)
        {
            OfflineLibraries.Write(root, $"{name} (2020)/{name} (2020).mkv");
        }

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Trickplay Move", "movies", root);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var library = _factory.Services.GetRequiredService<ILibraryManager>();
        var trickplay = _factory.Services.GetRequiredService<ITrickplayManager>();
        var movies = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie&fields=Path", token))!["Items"]!.AsArray()
            .OfType<JsonObject>()
            .Where(m => m["Path"]!.GetValue<string>().StartsWith(root, StringComparison.Ordinal))
            .ToDictionary(m => Path.GetFileNameWithoutExtension(m["Path"]!.GetValue<string>()).Replace(" (2020)", string.Empty, StringComparison.Ordinal), m => library.GetItemById(Guid.Parse(m["Id"]!.GetValue<string>()))!, StringComparer.Ordinal);

        var dbFactory = _factory.Services.GetRequiredService<IDbContextFactory<JellyfinDbContext>>();
        var db = await dbFactory.CreateDbContextAsync(token);
        await using (db)
        {
            foreach (var movie in movies.Values)
            {
                db.TrickplayInfos.Add(new TrickplayInfo { ItemId = movie.Id, Width = 320, Height = 180, TileWidth = 10, TileHeight = 10, ThumbnailCount = 3, Interval = 10000, Bandwidth = 1000 });
            }

            await db.SaveChangesAsync(token);
        }

        string Oldest(string name) => Path.Combine(movies[name].GetInternalMetadataPath(), "trickplay", "320");
        string Later(string name) => Path.Combine(movies[name].GetInternalMetadataPath(), "trickplay", "320 - 10x10");
        string Now(string name) => trickplay.GetTrickplayDirectory(movies[name], 10, 10, 320, false);

        void Tiles(string folder, params string[] tiles)
        {
            Directory.CreateDirectory(folder);
            foreach (var tile in tiles)
            {
                File.WriteAllText(Path.Combine(folder, tile), folder.EndsWith("320", StringComparison.Ordinal) ? "oldest" : "later");
            }
        }

        Tiles(Oldest("Oldest Place"), "0.jpg", "1.jpg");
        Tiles(Later("Later Place"), "0.jpg");
        Tiles(Oldest("Both Places"), "0.jpg", "1.jpg");
        Tiles(Later("Both Places"), "1.jpg", "2.jpg");

        void Note(string title)
        {
            recorder.Note("-- " + title);
            foreach (var name in names)
            {
                string Held(string folder) => Directory.Exists(folder)
                    ? "[" + string.Join(", ", Directory.GetFiles(folder).Select(f => $"{Path.GetFileName(f)} ({File.ReadAllText(f)})").Order(StringComparer.Ordinal)) + "]"
                    : "no folder";
                recorder.Note($"{name}: oldest place {Held(Oldest(name))}; later place {Held(Later(name))}; place looked in now {Held(Now(name))}");
            }
        }

        Note("as older servers left them");

        void Migrate()
        {
            using var scope = _factory.Services.CreateScope();
            ActivatorUtilities.CreateInstance<MoveTrickplayFiles>(scope.ServiceProvider).Perform();
        }

        Migrate();
        Note("after the migration");

        Migrate();
        Note("after the migration is run again");

        recorder.Verify(Suite, "flow-trickplay-move-migration");
    }
}
