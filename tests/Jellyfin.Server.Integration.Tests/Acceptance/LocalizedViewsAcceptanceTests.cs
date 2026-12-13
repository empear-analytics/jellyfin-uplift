using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations;
using Jellyfin.Server.Migrations.Routines;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// The migration that folds the views older servers made under each translation of a view's name
/// into the one view the server looks up now, run on views left as they left them: two Live TV
/// views under older translations, neither of them the view the server looks up, holding channels
/// and display preferences and listed in the user's view order and exclusions; a Movies view that
/// is the one the server looks up, next to an older one holding a folder; and a Music view kept
/// in a folder of its own, as views made for one user are. The migration is run twice. Recorded:
/// the views, where their children are, the user's view order and exclusions, and which views
/// hold display preferences.
/// </summary>
/// <remarks>
/// The routine is internal to the server, so it is found by name and run, as in
/// <see cref="MergeDuplicatePeopleAcceptanceTests"/>, in a scope of the server's container; the
/// views are made through the library manager, as the server makes them.
/// </remarks>
public sealed class LocalizedViewsAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "LocalizedViews";

    private readonly AcceptanceApplicationFactory _factory;

    public LocalizedViewsAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task LocalizedViews_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();

        var library = _factory.Services.GetRequiredService<ILibraryManager>();
        var paths = _factory.Services.GetRequiredService<IServerApplicationPaths>();
        var views = Path.Combine(paths.InternalMetadataPath, "views");
        var labels = new Dictionary<Guid, string>();

        Guid Canonical(CollectionType type)
            => library.GetNewItemId(Path.Combine(views, type.ToString()) + "_namedview_" + type, typeof(UserView));

        UserView View(string label, CollectionType type, string folder, Guid id, DateTime created)
        {
            var view = new UserView { Id = id, Path = Path.Combine(views, folder), Name = label, ViewType = type, DateCreated = created, DateModified = created };
            library.CreateItem(view, null);
            labels[id] = label;
            return view;
        }

        void Child(string label, UserView parent, Guid id)
        {
            library.CreateItem(new Folder { Id = id, Name = label, Path = Path.Combine(parent.Path, label), ParentId = parent.Id }, parent);
            labels[id] = label;
        }

        var older = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var newer = new DateTime(2022, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var television = View("Télévision", CollectionType.livetv, "livetv", Guid.Parse("7a7a7a7a-0000-4000-8000-000000000001"), newer);
        var tvDirect = View("TV en direct", CollectionType.livetv, "LiveTv", Guid.Parse("7a7a7a7a-0000-4000-8000-000000000002"), older);
        var emptyTv = View("Live-TV", CollectionType.livetv, "livetv", Guid.Parse("7a7a7a7a-0000-4000-8000-000000000003"), older);
        Child("Channel One", television, Guid.Parse("7b7b7b7b-0000-4000-8000-000000000001"));
        Child("Channel Two", television, Guid.Parse("7b7b7b7b-0000-4000-8000-000000000002"));
        Child("Channel Three", tvDirect, Guid.Parse("7b7b7b7b-0000-4000-8000-000000000003"));

        var movies = View("Movies", CollectionType.movies, "movies", Canonical(CollectionType.movies), newer);
        var films = View("Films", CollectionType.movies, "movies", Guid.Parse("7a7a7a7a-0000-4000-8000-000000000004"), older);
        Child("Old Film Folder", films, Guid.Parse("7b7b7b7b-0000-4000-8000-000000000004"));
        Child("Film Folder", movies, Guid.Parse("7b7b7b7b-0000-4000-8000-000000000005"));

        var musique = View("Musique", CollectionType.music, Guid.NewGuid().ToString("N"), Guid.Parse("7a7a7a7a-0000-4000-8000-000000000005"), older);
        Child("Album Folder", musique, Guid.Parse("7b7b7b7b-0000-4000-8000-000000000006"));

        labels[Canonical(CollectionType.livetv)] = "Live TV (the view looked up now)";
        labels[movies.Id] = "Movies (the view looked up now)";

        // Display preferences and the user's view order and exclusions, keyed by the old views.
        foreach (var view in new[] { television, tvDirect, films })
        {
            var body = $$"""{"Id":"{{view.Id}}","ViewType":"Poster","SortBy":"SortName","SortOrder":"Ascending","RememberIndexing":false,"RememberSorting":true,"PrimaryImageHeight":250,"PrimaryImageWidth":250,"CustomPrefs":{"chosen":"{{view.Name}}"},"ScrollDirection":"Horizontal","ShowBackdrop":true,"ShowSidebar":false,"Client":"acceptance"}""";
            using var content = new StringContent(body, Encoding.UTF8, "application/json");
            using var response = await client.PostAsync(new Uri($"/DisplayPreferences/{view.Id:N}?userId={user}&client=acceptance", UriKind.Relative), content, token);
            recorder.Note($"display preferences for {view.Name}: {(int)response.StatusCode}");
        }

        var configuration = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Configuration"]!.AsObject();
        configuration["OrderedViews"] = new JsonArray(tvDirect.Id.ToString("N"), films.Id.ToString("N"), television.Id.ToString("N"), musique.Id.ToString("N"));
        configuration["MyMediaExcludes"] = new JsonArray(television.Id.ToString("N"), emptyTv.Id.ToString("N"));
        using (var content = new StringContent(configuration.ToJsonString(), Encoding.UTF8, "application/json"))
        using (var response = await client.PostAsync(new Uri($"/Users/Configuration?userId={user}", UriKind.Relative), content, token))
        {
            recorder.Note($"view order and exclusions saved: {(int)response.StatusCode}");
        }

        var dbFactory = _factory.Services.GetRequiredService<IDbContextFactory<JellyfinDbContext>>();
        string Label(Guid? id) => id is Guid g ? labels.GetValueOrDefault(g, "another item") : "none";

        async Task NoteAsync(string title)
        {
            recorder.Note("-- " + title);
            var context = await dbFactory.CreateDbContextAsync(token);
            await using (context)
            {
                var rows = await context.BaseItems.Where(b => labels.Keys.Contains(b.Id)).Select(b => new { b.Id, b.Type, b.Name, b.ParentId, b.TopParentId }).ToListAsync(token);
                foreach (var row in rows.Where(r => r.Type.EndsWith("UserView", StringComparison.Ordinal)).OrderBy(r => Label(r.Id), StringComparer.Ordinal))
                {
                    recorder.Note($"view {Label(row.Id)}: named {row.Name}");
                }

                foreach (var row in rows.Where(r => !r.Type.EndsWith("UserView", StringComparison.Ordinal)).OrderBy(r => Label(r.Id), StringComparer.Ordinal))
                {
                    var ancestors = await context.AncestorIds.Where(a => a.ItemId.Equals(row.Id)).Select(a => a.ParentItemId).ToListAsync(token);
                    recorder.Note($"{Label(row.Id)}: parent {Label(row.ParentId)}, top parent {Label(row.TopParentId)}, ancestors [{string.Join(", ", ancestors.Select(a => Label(a)).Order(StringComparer.Ordinal))}]");
                }

                var gone = labels.Where(l => !rows.Any(r => r.Id.Equals(l.Key))).Select(l => l.Value).Order(StringComparer.Ordinal);
                recorder.Note($"not stored: {string.Join(", ", gone.DefaultIfEmpty("nothing"))}");

                var preferences = await context.DisplayPreferences.Select(d => d.ItemId).ToListAsync(token);
                var itemPreferences = await context.ItemDisplayPreferences.Select(d => d.ItemId).ToListAsync(token);
                recorder.Note($"display preferences for: [{string.Join(", ", preferences.Where(p => labels.ContainsKey(p)).Select(p => Label(p)).Order(StringComparer.Ordinal))}]; item display preferences for: [{string.Join(", ", itemPreferences.Where(p => labels.ContainsKey(p)).Select(p => Label(p)).Order(StringComparer.Ordinal))}]");
            }

            var saved = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Configuration"]!;
            string List(string key) => string.Join(", ", (saved[key] as JsonArray ?? []).Select(v => Guid.TryParse(v!.GetValue<string>(), out var g) ? Label(g) : v!.GetValue<string>()));
            recorder.Note($"view order: [{List("OrderedViews")}]; excluded: [{List("MyMediaExcludes")}]");
        }

        await NoteAsync("as older servers left them");

        async Task MigrateAsync()
        {
            var type = typeof(MergeDuplicatePeople).Assembly.GetType("Jellyfin.Server.Migrations.Routines.ConsolidateLocalizedUserViews", true)!;
            var scope = _factory.Services.CreateAsyncScope();
            await using (scope)
            {
                var routine = ActivatorUtilities.CreateInstance(scope.ServiceProvider, type);
                await (Task)type.GetMethod("PerformAsync")!.Invoke(routine, [token])!;
            }
        }

        await MigrateAsync();
        await NoteAsync("after the migration");

        await MigrateAsync();
        await NoteAsync("after the migration is run again");

        recorder.Verify(Suite, "flow-localized-views");
    }
}
