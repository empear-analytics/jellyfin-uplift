using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Server.Migrations.Routines;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// The migration that merges music artists whose names differ only in letter case, run on a
/// library left in the state older servers produced: an artist folder "Thirty Seconds To Mars"
/// with two albums, and a second artist "THIRTY SECONDS TO MARS" that is a favourite, holds one
/// of the albums and is an ancestor of a track already under the first. The migration is run
/// twice. Recorded: the artists, their albums, how many items are below each, and the favourites.
/// </summary>
/// <remarks>
/// As in <see cref="MergeDuplicatePeopleAcceptanceTests"/>, the routine is run in a scope of the
/// server's container, and the duplicates are written to the database directly.
/// </remarks>
public sealed class MergeDuplicateArtistsAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "MergeDuplicateArtists";

    private readonly AcceptanceApplicationFactory _factory;

    public MergeDuplicateArtistsAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task MergeDuplicateArtists_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "merge-artists-" + Path.GetFileName(_factory.Root));

        foreach (var (album, track) in new[] { ("First Album", "01 - Opening"), ("Second Album", "01 - Closing") })
        {
            OfflineLibraries.Write(root, $"Thirty Seconds To Mars/{album}/{track}.mp3", "not real audio");
        }

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Merge Artists", "music", root);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var dbFactory = _factory.Services.GetRequiredService<IDbContextFactory<JellyfinDbContext>>();
        const string ArtistType = "MediaBrowser.Controller.Entities.Audio.MusicArtist";

        async Task<JsonObject[]> ItemsAsync(string query)
            => JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&fields=Path,ParentId&{query}", token))!["Items"]!.AsArray().OfType<JsonObject>().ToArray();

        var albums = (await ItemsAsync("includeItemTypes=MusicAlbum"))
            .Where(a => a["Path"]?.GetValue<string>().StartsWith(root, StringComparison.Ordinal) == true)
            .ToDictionary(a => a["Name"]!.GetValue<string>(), a => Guid.Parse(a["Id"]!.GetValue<string>()), StringComparer.Ordinal);
        var tracks = (await ItemsAsync("includeItemTypes=Audio"))
            .Where(a => a["Path"]?.GetValue<string>().StartsWith(root, StringComparison.Ordinal) == true)
            .ToDictionary(a => Path.GetFileNameWithoutExtension(a["Path"]!.GetValue<string>()), a => Guid.Parse(a["Id"]!.GetValue<string>()), StringComparer.Ordinal);

        async Task NoteAsync(string title)
        {
            recorder.Note("-- " + title);
            var context = await dbFactory.CreateDbContextAsync(token);
            await using (context)
            {
                var artists = await context.BaseItems
                    .Where(b => b.Type == ArtistType && EF.Functions.Like(b.Name, "thirty seconds to mars"))
                    .Select(b => new { b.Id, b.Name })
                    .ToListAsync(token);
                foreach (var artist in artists.OrderBy(a => a.Name, StringComparer.Ordinal))
                {
                    var children = await context.BaseItems.Where(b => b.ParentId.Equals(artist.Id)).Select(b => b.Name).ToListAsync(token);
                    var below = await context.AncestorIds.Where(a => a.ParentItemId.Equals(artist.Id)).CountAsync(token);
                    var favourite = JsonNode.Parse(await client.GetStringAsync($"/Items/{artist.Id:N}?userId={user}", token))!["UserData"]?["IsFavorite"]?.GetValue<bool>() == true;
                    recorder.Note($"artist \"{artist.Name}\"{(favourite ? " (favourite)" : string.Empty)}: children [{string.Join(", ", children.Order(StringComparer.Ordinal))}], items below {below}");
                }
            }
        }

        await NoteAsync("after the scan");

        // The duplicate older servers left, with references in every place the migration moves.
        var library = _factory.Services.GetRequiredService<ILibraryManager>();
        var keeper = library.GetItemList(new MediaBrowser.Controller.Entities.InternalItemsQuery { IncludeItemTypes = [Jellyfin.Data.Enums.BaseItemKind.MusicArtist], Name = "Thirty Seconds To Mars" })
            .OrderByDescending(a => a.Path?.StartsWith(root, StringComparison.Ordinal) == true)
            .First();
        recorder.Note($"the first artist is the {(keeper.Path?.StartsWith(root, StringComparison.Ordinal) == true ? "library folder" : "artist from the tags")}");

        var upperId = Guid.NewGuid();
        var upperPath = Path.Combine(Path.GetDirectoryName(MusicArtist.GetPath("Thirty Seconds To Mars"))!, "THIRTY SECONDS TO MARS (older server)");
        Directory.CreateDirectory(upperPath);
        var db = await dbFactory.CreateDbContextAsync(token);
        await using (db)
        {
            var row = await db.BaseItems.AsNoTracking().SingleAsync(b => b.Id.Equals(keeper.Id), token);
            row.Id = upperId;
            row.Name = "THIRTY SECONDS TO MARS";
            row.Path = upperPath;
            row.ParentId = null;
            row.PresentationUniqueKey = upperId.ToString("N");
            db.BaseItems.Add(row);
            await db.SaveChangesAsync(token);

            await db.BaseItems.Where(b => b.Id.Equals(albums["Second Album"])).ExecuteUpdateAsync(s => s.SetProperty(b => b.ParentId, upperId), token);
            var track = await db.BaseItems.SingleAsync(b => b.Id.Equals(tracks["01 - Opening"]), token);
            var duplicate = await db.BaseItems.SingleAsync(b => b.Id.Equals(upperId), token);
            db.AncestorIds.Add(new AncestorId { ItemId = track.Id, Item = track, ParentItemId = duplicate.Id, ParentItem = duplicate });
            await db.SaveChangesAsync(token);
        }

        using (await client.PostAsync(new Uri($"/UserFavoriteItems/{upperId:N}?userId={user}", UriKind.Relative), null, token))
        {
        }

        await NoteAsync("with the duplicate older servers left");

        async Task MigrateAsync()
        {
            var scope = _factory.Services.CreateAsyncScope();
            await using (scope)
            {
                var routine = ActivatorUtilities.CreateInstance<MergeDuplicateMusicArtists>(scope.ServiceProvider);
                await routine.PerformAsync(token);
            }
        }

        await MigrateAsync();
        await NoteAsync("after the migration");

        await MigrateAsync();
        await NoteAsync("after the migration is run again");

        recorder.Verify(Suite, "flow-merge-duplicate-artists");
    }
}
