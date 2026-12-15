using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Server.Implementations.Item;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.IO;
using MediaBrowser.Controller.Library;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// What the database clean-up after a library scan removes: a movie and a folder whose parent is
/// gone (the folder with a movie of its own), the extracted attachments and subtitles of the
/// movie, and a genre no item has any more; beside a scanned movie and its genre, which stay.
/// Recorded: before and after the scan, which items exist, which of them have a parent that is
/// gone, whether the extracted folders and the movie's file are there, and the genres in the
/// database.
/// </summary>
/// <remarks>
/// A class of its own. Items whose parent is gone are made in process, below the placeholder item
/// the repository keeps (which counts as no parent), as the database's foreign key rules out a
/// parent that does not exist; the genre without items is written to the database directly.
/// </remarks>
public sealed class DeadItemsAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "DeadItems";

    private readonly AcceptanceApplicationFactory _factory;

    public DeadItemsAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task DeadItems_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "dead-items-" + Path.GetFileName(_factory.Root));
        var libraryManager = _factory.Services.GetRequiredService<ILibraryManager>();
        var pathManager = _factory.Services.GetRequiredService<IPathManager>();
        var dbProvider = _factory.Services.GetRequiredService<IDbContextFactory<JellyfinDbContext>>();

        OfflineLibraries.Write(root, "movies/Alive (2020)/Alive (2020).mkv");
        OfflineLibraries.Write(root, "movies/Alive (2020)/Alive (2020).nfo", "<?xml version=\"1.0\" encoding=\"utf-8\"?><movie><title>Alive</title><genre>Kept Genre</genre></movie>");
        OfflineLibraries.Write(root, "elsewhere/Orphan (2021).mkv");
        OfflineLibraries.Write(root, "elsewhere/folder/Orphan Child (2022).mkv");
        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Dead Item Movies", "movies", Path.Combine(root, "movies"));
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        static Guid IdOf(string name) => new(SHA256.HashData(Encoding.UTF8.GetBytes("acceptance-dead-items/" + name)).AsSpan(0, 16));
        var alive = libraryManager.GetItemList(new InternalItemsQuery { Name = "Alive", Recursive = true }).Single(i => i.Path?.StartsWith(root, StringComparison.Ordinal) == true);
        var orphan = new Movie { Id = IdOf("orphan"), Name = "Orphan", Path = Path.Combine(root, "elsewhere", "Orphan (2021).mkv"), ParentId = BaseItemRepository.PlaceholderId };
        var folder = new Folder { Id = IdOf("folder"), Name = "Orphan Folder", Path = Path.Combine(root, "elsewhere", "folder"), ParentId = BaseItemRepository.PlaceholderId };
        var child = new Movie { Id = IdOf("child"), Name = "Orphan Child", Path = Path.Combine(root, "elsewhere", "folder", "Orphan Child (2022).mkv"), ParentId = folder.Id };
        libraryManager.CreateItem(orphan, null);
        libraryManager.CreateItem(folder, null);
        libraryManager.CreateItem(child, folder);

        var extracted = pathManager.GetExtractedDataPaths(orphan);
        foreach (var path in extracted)
        {
            Directory.CreateDirectory(path);
            await File.WriteAllTextAsync(Path.Combine(path, "extracted.bin"), "extracted", token);
        }

        var aliveExtracted = pathManager.GetExtractedDataPaths(alive);
        foreach (var path in aliveExtracted)
        {
            Directory.CreateDirectory(path);
        }

        var context = await dbProvider.CreateDbContextAsync(token);
        await using (context)
        {
            context.ItemValues.Add(new ItemValue { ItemValueId = IdOf("genre"), Type = ItemValueType.Genre, Value = "Unused Genre", CleanValue = "unused genre" });
            await context.SaveChangesAsync(token);
        }

        var items = new (string Name, Guid Id)[] { ("Alive", alive.Id), ("Orphan", orphan.Id), ("Orphan Folder", folder.Id), ("Orphan Child", child.Id) };
        await NoteAsync("before the scan");
        await _factory.ScanLibraryAsync();
        await NoteAsync("after the scan");

        recorder.Verify(Suite, "flow-dead-items");

        async Task NoteAsync(string step)
        {
            recorder.Note($"== {step}");
            var dead = libraryManager.GetItemIds(new InternalItemsQuery { HasDeadParentId = true }).ToHashSet();
            foreach (var (name, id) in items)
            {
                var item = libraryManager.GetItemById(id);
                recorder.Note($"{name}: {(item is null ? "gone" : dead.Contains(id) ? "there, parent gone" : "there")}");
            }

            recorder.Note($"orphan's extracted folders: {Folders(extracted)}; its file: {(File.Exists(orphan.Path) ? "there" : "gone")}");
            recorder.Note($"Alive's extracted folders: {Folders(aliveExtracted)}");

            var genres = await QueryGenresAsync();
            recorder.Note($"genres in the database: {string.Join(", ", genres)}");
        }

        static string Folders(IReadOnlyList<string> paths)
        {
            var kinds = new[] { "attachments", "subtitles", "trickplay", "trickplay beside the media", "chapter images" };
            return string.Join(", ", paths.Select((p, i) => $"{(i < kinds.Length ? kinds[i] : "folder " + i)} {(Directory.Exists(p) ? "there" : "gone")}"));
        }

        async Task<string[]> QueryGenresAsync()
        {
            var db = await dbProvider.CreateDbContextAsync(token);
            await using (db)
            {
                var values = await db.ItemValues.AsNoTracking()
                    .Where(v => v.Type == ItemValueType.Genre)
                    .Select(v => new { v.Value, Used = v.BaseItemsMap!.Any() })
                    .ToListAsync(token);
                return values.Select(v => $"{v.Value} ({(v.Used ? "used" : "unused")})").Order(StringComparer.Ordinal).ToArray();
            }
        }
    }
}
