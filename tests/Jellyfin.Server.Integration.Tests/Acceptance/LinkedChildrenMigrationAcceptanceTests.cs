using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Emby.Server.Implementations.ScheduledTasks.Tasks;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Server.Migrations.Routines;
using MediaBrowser.Controller;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// The migration that moves linked children out of the items' stored data into their own table, run
/// on a movie library as an older server left it: a collection whose entries point at their items
/// by a path relative to it, by id, by a path after a stale id, by library id, by nothing that
/// resolves, twice, and with types given as numbers, names and nonsense; a playlist that lists one
/// movie twice; a playlist that has its rows already; a movie with local and linked alternate
/// versions, one of them a plain video, one owned by it, one listed by a path nothing has; a movie
/// whose linked children are not a list; a movie whose stored data is not JSON; an item whose
/// library was removed; one whose file is gone; one outside every library; one under the internal
/// metadata; one in a library whose definition is gone; and rows whose child or parent no longer
/// exists; and one in a folder whose name starts with the library's. The migration is run twice,
/// then again with a second library whose folder is empty and one more item outside every library.
/// Recorded: what each run logs, the rows of each container and which of the items remain.
/// </summary>
/// <remarks>
/// As in <see cref="FixOwnerIdsAcceptanceTests"/>, the routine is run in a scope of the server's
/// container and the old state is written to the database directly, on a connection that does not
/// check foreign keys. The routine is given a logger factory that collects what it logs. The run
/// deletes items through the library, so this class has a server of its own. Log lines are sorted,
/// because the items are read in the order of their ids, and ids depend on the media folder.
/// </remarks>
public sealed class LinkedChildrenMigrationAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "LinkedChildrenMigration";

    private readonly AcceptanceApplicationFactory _factory;

    public LinkedChildrenMigrationAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task LinkedChildrenMigration_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var paths = _factory.Services.GetRequiredService<IServerApplicationPaths>();
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "linked-children-" + Path.GetFileName(_factory.Root));
        var outside = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "outside-" + Path.GetFileName(_factory.Root));
        var empty = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "empty-" + Path.GetFileName(_factory.Root));

        foreach (var name in new[] { "Alpha", "Bravo", "Charlie", "Delta", "Echo" })
        {
            OfflineLibraries.Write(root, $"{name} (2020)/{name} (2020).mkv");
        }

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Linked Children", "movies", root);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var dbFactory = _factory.Services.GetRequiredService<IDbContextFactory<JellyfinDbContext>>();
        var labels = new Dictionary<Guid, string>();
        var ids = new Dictionary<string, Guid>(StringComparer.Ordinal);
        var moviePaths = new Dictionary<string, string>(StringComparer.Ordinal);

        var context0 = await dbFactory.CreateDbContextAsync(token);
        await using (context0)
        {
            var rows = await context0.BaseItems.Where(b => b.Path != null && b.Path.StartsWith(root)).Select(b => new { b.Id, b.Path }).ToListAsync(token);
            foreach (var row in rows.Where(r => r.Path!.EndsWith(".mkv", StringComparison.Ordinal)))
            {
                var label = Path.GetFileNameWithoutExtension(row.Path)!.Replace(" (2020)", string.Empty, StringComparison.Ordinal);
                labels[row.Id] = label;
                ids[label] = row.Id;
                moviePaths[label] = row.Path!;
            }

            var library = await context0.BaseItems.SingleAsync(b => b.Type == "MediaBrowser.Controller.Entities.CollectionFolder" && b.Name == "Linked Children", token);
            labels[library.Id] = "the library";
            ids["the library"] = library.Id;
        }

        async Task<Guid> CreateAsync(string url, string? body, string label)
        {
            using var content = body is null ? null : new StringContent(body, Encoding.UTF8, "application/json");
            using var created = await client.PostAsync(new Uri(url, UriKind.Relative), content, token);
            var id = Guid.Parse(JsonNode.Parse(await created.Content.ReadAsStringAsync(token))!["Id"]!.GetValue<string>());
            labels[id] = label;
            ids[label] = id;
            return id;
        }

        await CreateAsync("/Collections?name=Legacy%20Set", null, "Legacy Set");
        await CreateAsync("/Playlists", JsonSerializer.Serialize(new { Name = "Legacy Mix", Ids = new[] { ids["Alpha"] }, UserId = user, MediaType = "Video" }), "Legacy Mix");
        await CreateAsync("/Playlists", JsonSerializer.Serialize(new { Name = "Kept Mix", Ids = new[] { ids["Delta"], ids["Bravo"] }, UserId = user, MediaType = "Video" }), "Kept Mix");

        // Making the first collection adds the collections library, which queues a scan in the
        // background; one that runs to the end is waited for, so it changes nothing written below.
        await _factory.RunTaskAsync<RefreshMediaLibraryTask>();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        foreach (var (label, id) in new[]
        {
            ("Alpha 4K", "7a7a7a7a-0000-4000-8000-000000000001"),
            ("Gone", "7a7a7a7a-0000-4000-8000-000000000002"),
            ("Elsewhere", "7a7a7a7a-0000-4000-8000-000000000003"),
            ("Cached", "7a7a7a7a-0000-4000-8000-000000000004"),
            ("Of a removed library", "7a7a7a7a-0000-4000-8000-000000000005"),
            ("Lost Library", "7a7a7a7a-0000-4000-8000-000000000006"),
            ("In the lost library", "7a7a7a7a-0000-4000-8000-000000000007"),
            ("an item that no longer exists", "7a7a7a7a-0000-4000-8000-000000000008"),
            ("a stale id", "7a7a7a7a-0000-4000-8000-000000000009"),
            ("Beside", "7a7a7a7a-0000-4000-8000-00000000000a"),
            ("Elsewhere too", "7a7a7a7a-0000-4000-8000-00000000000b"),
        })
        {
            ids[label] = Guid.Parse(id);
            labels[ids[label]] = label;
        }

        OfflineLibraries.Write(root, "Alpha (2020)/Alpha (2020) - 4K.mkv");
        var alpha4KPath = Path.Combine(root, "Alpha (2020)", "Alpha (2020) - 4K.mkv");
        string deltaData;

        var db = await dbFactory.CreateDbContextAsync(token);
        await using (db)
        {
            await db.Database.OpenConnectionAsync(token);
            await db.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys = OFF", token);

            async Task CopyAsync(string from, string label, Action<BaseItemEntity> change)
            {
                var row = await db.BaseItems.AsNoTracking().SingleAsync(b => b.Id.Equals(ids[from]), token);
                row.Id = ids[label];
                row.Name = label;
                row.PresentationUniqueKey = ids[label].ToString("N");
                change(row);
                db.BaseItems.Add(row);
            }

            await CopyAsync("Charlie", "Alpha 4K", r =>
            {
                r.Type = "MediaBrowser.Controller.Entities.Video";
                r.Path = alpha4KPath;
                r.OwnerId = ids["Alpha"];
            });
            await CopyAsync("Charlie", "Gone", r => r.Path = Path.Combine(root, "Gone (2020)", "Gone (2020).mkv"));
            await CopyAsync("Charlie", "Elsewhere", r => r.Path = Path.Combine(outside, "Elsewhere (2020).mkv"));
            await CopyAsync("Charlie", "Beside", r => r.Path = Path.Combine(root + "-beside", "Beside (2020).mkv"));
            await CopyAsync("Charlie", "Cached", r => r.Path = Path.Combine(paths.InternalMetadataPath, "library", "7a", "cached.mkv"));
            await CopyAsync("Charlie", "Of a removed library", r =>
            {
                r.Path = Path.Combine(root, "Removed (2020)", "Removed (2020).mkv");
                r.TopParentId = ids["an item that no longer exists"];
            });
            await CopyAsync("the library", "Lost Library", r => r.Path = Path.Combine(paths.DefaultUserViewsPath, "Lost Library"));
            await CopyAsync("Charlie", "In the lost library", r =>
            {
                r.Path = Path.Combine(outside, "Lost (2020).mkv");
                r.TopParentId = ids["Lost Library"];
            });
            db.AncestorIds.Add(new AncestorId { ItemId = ids["In the lost library"], ParentItemId = ids["Lost Library"], Item = null!, ParentItem = null! });
            await db.SaveChangesAsync(token);

            await db.BaseItems.Where(b => b.Id.Equals(ids["Echo"])).ExecuteUpdateAsync(s => s.SetProperty(b => b.OwnerId, ids["Alpha"]), token);
            await db.LinkedChildren.Where(l => l.ParentId.Equals(ids["Legacy Set"]) || l.ParentId.Equals(ids["Legacy Mix"])).ExecuteDeleteAsync(token);

            async Task SetDataAsync(string label, string property, string json)
            {
                var row = await db.BaseItems.SingleAsync(b => b.Id.Equals(ids[label]), token);
                var data = JsonNode.Parse(row.Data ?? "{}") as JsonObject ?? [];
                data[property] = JsonNode.Parse(json);
                row.Data = data.ToJsonString();
                await db.SaveChangesAsync(token);
            }

            string Json(object value) => JsonSerializer.Serialize(value);

            var setPath = (await db.BaseItems.AsNoTracking().SingleAsync(b => b.Id.Equals(ids["Legacy Set"]), token)).Path!;
            await SetDataAsync("Legacy Set", "LinkedChildren", Json(new object[]
            {
                new { Path = Path.GetRelativePath(setPath, moviePaths["Delta"]), Type = 1 },
                new { ItemId = ids["Alpha"].ToString(), Type = 0 },
                new { ItemId = ids["a stale id"].ToString(), Path = moviePaths["Bravo"] },
                new { LibraryItemId = ids["Charlie"].ToString(), Type = "Shortcut" },
                new { ItemId = "not an id", Path = "not/there.mkv" },
                new { ItemId = ids["Alpha"].ToString(), Type = "Nonsense" },
                new { ItemId = Guid.Empty.ToString(), Path = "bad\0path.mkv" },
                new { Path = Path.Combine("..", "..", "..", "nowhere.mkv") },
            }));
            await SetDataAsync("Legacy Mix", "LinkedChildren", Json(new object[]
            {
                new { ItemId = ids["Bravo"].ToString() },
                new { ItemId = ids["Bravo"].ToString() },
                new { Path = moviePaths["Delta"] },
            }));
            await SetDataAsync("Kept Mix", "LinkedChildren", Json(new object[] { new { ItemId = ids["Charlie"].ToString() } }));
            await SetDataAsync("Alpha", "LocalAlternateVersions", Json(new object[] { alpha4KPath, Path.Combine(root, "Alpha (2020)", "Alpha (2020) - 8K.mkv"), 5, string.Empty }));
            await SetDataAsync("Alpha", "LinkedAlternateVersions", Json(new object[]
            {
                new { ItemId = ids["Charlie"].ToString() },
                new { ItemId = ids["Echo"].ToString() },
                new { Path = "nowhere.mkv" },
            }));
            await SetDataAsync("Bravo", "LinkedChildren", "\"not a list\"");

            var delta = await db.BaseItems.SingleAsync(b => b.Id.Equals(ids["Delta"]), token);
            deltaData = delta.Data!;
            delta.Data = "{\"LinkedChildren\": [";
            await db.SaveChangesAsync(token);

            db.LinkedChildren.Add(new LinkedChildEntity { ParentId = ids["Legacy Set"], ChildId = ids["an item that no longer exists"], ChildType = LinkedChildType.Manual, SortOrder = 99 });
            db.LinkedChildren.Add(new LinkedChildEntity { ParentId = ids["an item that no longer exists"], ChildId = ids["Bravo"], ChildType = LinkedChildType.Manual, SortOrder = 0 });
            await db.SaveChangesAsync(token);
        }

        string Scrub(string text)
        {
            foreach (var (id, label) in labels)
            {
                text = text.Replace(id.ToString(), label, StringComparison.OrdinalIgnoreCase).Replace(id.ToString("N"), label, StringComparison.OrdinalIgnoreCase);
            }

            return text.Replace(outside, "<outside>", StringComparison.Ordinal)
                .Replace(empty, "<empty>", StringComparison.Ordinal)
                .Replace(root, "<media>", StringComparison.Ordinal)
                .Replace("\0", "<nul>", StringComparison.Ordinal)
                .Replace(paths.InternalMetadataPath, "<metadata>", StringComparison.Ordinal)
                .Replace(paths.DefaultUserViewsPath, "<views>", StringComparison.Ordinal)
                .Replace('\\', '/');
        }

        async Task RunAsync(string title)
        {
            recorder.Note("-- " + title);
            var log = new CollectingLoggerFactory();
            var scope = _factory.Services.CreateAsyncScope();
            await using (scope)
            {
                var type = typeof(MergeDuplicatePeople).Assembly.GetType("Jellyfin.Server.Migrations.Routines.MigrateLinkedChildren", true)!;
                var routine = ActivatorUtilities.CreateInstance(scope.ServiceProvider, type, log);
                type.GetMethod("Perform")!.Invoke(routine, null);
            }

            foreach (var line in log.Lines.Select(Scrub).Order(StringComparer.Ordinal))
            {
                recorder.Note("  " + line);
            }

            var context = await dbFactory.CreateDbContextAsync(token);
            await using (context)
            {
                string Label(Guid id) => labels.GetValueOrDefault(id, "another item");
                foreach (var parent in new[] { "Legacy Set", "Legacy Mix", "Kept Mix", "Alpha", "an item that no longer exists" })
                {
                    var rows = await context.LinkedChildren.Where(l => l.ParentId.Equals(ids[parent])).OrderBy(l => l.SortOrder).ThenBy(l => l.ChildType).ToListAsync(token);
                    recorder.Note($"{parent}: {string.Join(", ", rows.Select(r => $"#{r.SortOrder} {Label(r.ChildId)} ({r.ChildType})").DefaultIfEmpty("no rows"))}");
                }

                var known = labels.Keys.ToArray();
                var kept = await context.BaseItems.Where(b => known.Contains(b.Id)).Select(b => b.Id).ToListAsync(token);
                recorder.Note($"stored: {string.Join(", ", kept.Select(Label).Order(StringComparer.Ordinal))}");
            }
        }

        try
        {
            await RunAsync("the migration");
            await RunAsync("the migration run again");

            await OfflineLibraries.AddAsync(_factory, client, "Empty Shelf", "movies", empty);
            await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
            var again = await dbFactory.CreateDbContextAsync(token);
            await using (again)
            {
                var known = labels.Keys.ToArray();
                var kept = await again.BaseItems.Where(b => known.Contains(b.Id)).Select(b => b.Id).ToListAsync(token);
                recorder.Note($"-- a second library is added; stored: {string.Join(", ", kept.Select(id => labels[id]).Order(StringComparer.Ordinal))}");
                var row = await again.BaseItems.AsNoTracking().SingleAsync(b => b.Id.Equals(ids["Charlie"]), token);
                row.Id = ids["Elsewhere too"];
                row.Name = "Elsewhere too";
                row.PresentationUniqueKey = row.Id.ToString("N");
                row.Path = Path.Combine(outside, "Elsewhere Too (2020).mkv");
                again.BaseItems.Add(row);
                await again.SaveChangesAsync(token);
            }

            await RunAsync("the migration with a second library whose folder is empty");
        }
        finally
        {
            var context = await dbFactory.CreateDbContextAsync(token);
            await using (context)
            {
                await context.BaseItems.Where(b => b.Id.Equals(ids["Delta"])).ExecuteUpdateAsync(s => s.SetProperty(b => b.Data, deltaData), token);
            }
        }

        recorder.Verify(Suite, "flow-linked-children-migration");
    }

    private sealed class CollectingLoggerFactory : ILoggerFactory, ILogger
    {
        private readonly object _gate = new();

        public List<string> Lines { get; } = [];

        public ILogger CreateLogger(string categoryName) => this;

        public void AddProvider(ILoggerProvider provider)
        {
        }

        public void Dispose()
        {
        }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
            => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel > LogLevel.Trace;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (_gate)
            {
                Lines.Add($"{logLevel}: {formatter(state, exception)}{(exception is null ? string.Empty : $" ({exception.GetType().Name})")}");
            }
        }
    }
}
