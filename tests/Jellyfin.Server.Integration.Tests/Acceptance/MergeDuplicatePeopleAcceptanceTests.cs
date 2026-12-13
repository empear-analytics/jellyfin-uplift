using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Server.Migrations.Routines;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// The migration that merges people whose names differ only in letter case, run on a library
/// left in the state older servers produced: three movies crediting "Jane Doe" (one as "JANE
/// DOE"), a second person item "JANE DOE" that is a favourite, and a further lookup row "jane
/// doe" crediting the first movie twice, once in a new role and once in the role it has. The migration
/// is run twice. Recorded: the people the server lists, each movie's cast and the favourites.
/// </summary>
/// <remarks>
/// A fresh server marks its migrations as done without running them, so the test runs the
/// routine the way the server's migration service does, in a scope of the server's container.
/// The duplicates are written to the database directly, as only older servers could make them.
/// </remarks>
public sealed class MergeDuplicatePeopleAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "MergeDuplicatePeople";

    private readonly AcceptanceApplicationFactory _factory;

    public MergeDuplicatePeopleAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task MergeDuplicatePeople_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "merge-people-" + Path.GetFileName(_factory.Root));

        static string Nfo(string title, string actor, string role)
            => $"<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<movie><title>{title}</title><actor><name>{actor}</name><role>{role}</role></actor><actor><name>Someone Else</name><role>Friend</role></actor></movie>\n";

        OfflineLibraries.Write(root, "First Credit (2020)/First Credit (2020).mkv");
        OfflineLibraries.Write(root, "First Credit (2020)/movie.nfo", Nfo("First Credit", "Jane Doe", "Hero"));
        OfflineLibraries.Write(root, "Second Credit (2021)/Second Credit (2021).mkv");
        OfflineLibraries.Write(root, "Second Credit (2021)/movie.nfo", Nfo("Second Credit", "JANE DOE", "Villain"));
        OfflineLibraries.Write(root, "Third Credit (2022)/Third Credit (2022).mkv");
        OfflineLibraries.Write(root, "Third Credit (2022)/movie.nfo", Nfo("Third Credit", "Jane Doe", "Mentor"));

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Merge People", "movies", root);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var movies = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie&fields=Path", token))!["Items"]!.AsArray()
            .OfType<JsonObject>()
            .Where(m => m["Path"]!.GetValue<string>().StartsWith(root, StringComparison.Ordinal))
            .ToDictionary(m => m["Name"]!.GetValue<string>(), m => Guid.Parse(m["Id"]!.GetValue<string>()), StringComparer.Ordinal);

        async Task NoteAsync(string title)
        {
            recorder.Note("-- " + title);
            var people = JsonNode.Parse(await client.GetStringAsync($"/Persons?userId={user}&searchTerm=doe&fields=UserData", token))!["Items"]!.AsArray()
                .OfType<JsonObject>()
                .Select(p => $"{p["Name"]}{(p["UserData"]?["IsFavorite"]?.GetValue<bool>() == true ? " (favourite)" : string.Empty)}")
                .Order(StringComparer.Ordinal);
            recorder.Note($"people found by \"doe\": {string.Join(", ", people.DefaultIfEmpty("none"))}");
            foreach (var (name, id) in movies.OrderBy(m => m.Key, StringComparer.Ordinal))
            {
                var cast = (JsonNode.Parse(await client.GetStringAsync($"/Items/{id:N}?userId={user}", token))!["People"] as JsonArray ?? [])
                    .OfType<JsonObject>()
                    .Select(p => $"{p["Name"]} as {p["Role"]}")
                    .Order(StringComparer.Ordinal);
                recorder.Note($"{name}: {string.Join(", ", cast)}");
            }

            var dbFactory = _factory.Services.GetRequiredService<IDbContextFactory<JellyfinDbContext>>();
            var context = await dbFactory.CreateDbContextAsync(token);
            await using (context)
            {
                var rows = await context.Peoples.Where(p => EF.Functions.Like(p.Name, "jane doe")).Select(p => p.Name + "/" + p.PersonType + " with " + p.BaseItems!.Count + " credits").ToListAsync(token);
                var items = await context.BaseItems.Where(b => b.Type == "MediaBrowser.Controller.Entities.Person" && EF.Functions.Like(b.Name, "jane doe")).Select(b => b.Name).ToListAsync(token);
                recorder.Note($"lookup rows: {string.Join(", ", rows.Order(StringComparer.Ordinal))}; person items: {string.Join(", ", items.Order(StringComparer.Ordinal))}");
            }
        }

        await NoteAsync("after the scan");

        // The duplicates older servers left: a person item for each casing, and a lookup row
        // in a third casing crediting the first movie in a new role and in the role it has.
        var library = _factory.Services.GetRequiredService<ILibraryManager>();
        var original = library.GetOrCreatePerson("Jane Doe");
        var upper = new Person { Name = "JANE DOE", Id = Guid.NewGuid(), Path = Path.Combine(Path.GetDirectoryName(original.Path)!, "JANE DOE (older server)") };
        Directory.CreateDirectory(upper.Path);
        library.CreateItem(upper, null);
        using (await client.PostAsync(new Uri($"/UserFavoriteItems/{upper.Id:N}?userId={user}", UriKind.Relative), null, token))
        {
        }

        var factory = _factory.Services.GetRequiredService<IDbContextFactory<JellyfinDbContext>>();
        var db = await factory.CreateDbContextAsync(token);
        await using (db)
        {
            var movie = await db.BaseItems.SingleAsync(b => b.Id.Equals(movies["First Credit"]), token);
            var lower = new People { Id = Guid.NewGuid(), Name = "jane doe", PersonType = "Actor" };
            db.Peoples.Add(lower);
            db.PeopleBaseItemMap.Add(new PeopleBaseItemMap { ItemId = movie.Id, Item = movie, PeopleId = lower.Id, People = lower, Role = "Cameo", ListOrder = 5, SortOrder = 5 });
            db.PeopleBaseItemMap.Add(new PeopleBaseItemMap { ItemId = movie.Id, Item = movie, PeopleId = lower.Id, People = lower, Role = "Hero", ListOrder = 6, SortOrder = 6 });
            await db.SaveChangesAsync(token);
        }

        await NoteAsync("with the duplicates older servers left");

        async Task MigrateAsync()
        {
            var scope = _factory.Services.CreateAsyncScope();
            await using (scope)
            {
                var routine = ActivatorUtilities.CreateInstance<MergeDuplicatePeople>(scope.ServiceProvider);
                await routine.PerformAsync(token);
            }
        }

        await MigrateAsync();
        await NoteAsync("after the migration");

        await MigrateAsync();
        await NoteAsync("after the migration is run again");

        recorder.Verify(Suite, "flow-merge-duplicate-people");
    }
}
