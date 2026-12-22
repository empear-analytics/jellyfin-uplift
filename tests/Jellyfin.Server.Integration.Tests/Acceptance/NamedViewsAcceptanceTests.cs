using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// The views the server makes for a user (grouped libraries, user-specific libraries) and the sub
/// views it makes inside a library: the id each is given, which existing installations depend on,
/// with and without a parent and a view type; asking again for the same view, for it under another
/// name, after it has gone stale and after its parent was saved; and a view without a name.
/// Recorded: the ids as expected or not, and per request the name stored, whether the view was
/// saved again, and whether a refresh of it was queued and ran.
/// </summary>
/// <remarks>
/// The views are asked for in process, through the library manager and the user view manager, as
/// the user views listing asks for them, and read back from the database.
/// </remarks>
public sealed class NamedViewsAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "NamedViews";

    private static readonly Guid _parent = Guid.Parse("d4d4d4d4-0000-4000-8000-000000000001");

    private readonly AcceptanceApplicationFactory _factory;

    public NamedViewsAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task NamedViews_MatchRecording()
    {
        var library = await AcceptanceLibrary.GetAsync(_factory);
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var manager = _factory.Services.GetRequiredService<ILibraryManager>();
        var views = _factory.Services.GetRequiredService<IUserViewManager>();
        var adminId = Guid.Parse(System.Text.Json.Nodes.JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>());
        var admin = _factory.Services.GetRequiredService<IUserManager>().GetUserById(adminId)!;
        var dbProvider = _factory.Services.GetRequiredService<IDbContextFactory<JellyfinDbContext>>();
        var adminN = admin.Id.ToString("N", CultureInfo.InvariantCulture);
        var parentN = _parent.ToString("N", CultureInfo.InvariantCulture);
        var moviesFolder = library.Folders.Values.First(f => f.CollectionType == CollectionType.movies);
        var moviesN = moviesFolder.Id.ToString("N", CultureInfo.InvariantCulture);

        async Task<(string? Name, DateTime? Saved, DateTime? Refreshed)> StoredAsync(Guid id)
        {
            var db = await dbProvider.CreateDbContextAsync(token);
            await using (db.ConfigureAwait(false))
            {
                var row = await db.BaseItems.AsNoTracking().Where(b => b.Id.Equals(id)).Select(b => new { b.Name, b.DateLastSaved, b.DateLastRefreshed }).FirstOrDefaultAsync(token);
                return (row?.Name, row?.DateLastSaved, row?.DateLastRefreshed);
            }
        }

        // A refresh that was queued runs within moments; one that was not queued never runs.
        async Task<bool> RefreshedSinceAsync(Guid id, DateTime? before, bool expectRefresh)
        {
            for (var i = 0; i < (expectRefresh ? 600 : 30); i++)
            {
                var refreshed = (await StoredAsync(id)).Refreshed;
                if (refreshed is not null && refreshed > (before ?? DateTime.MinValue))
                {
                    return true;
                }

                await Task.Delay(100, token);
            }

            return false;
        }

        async Task<UserView> AskAsync(string label, Func<UserView> ask, bool expectRefresh)
        {
            var view = ask();
            var after = await StoredAsync(view.Id);
            var refreshed = await RefreshedSinceAsync(view.Id, null, expectRefresh);
            recorder.Note($"{label}: name stored \"{after.Name}\", view type {view.ViewType?.ToString() ?? "none"}, refreshed {refreshed}");
            return view;
        }

        async Task AgainAsync(string label, Guid id, Func<UserView> ask, bool expectRefresh)
        {
            var before = await StoredAsync(id);
            var view = ask();
            var after = await StoredAsync(id);
            var refreshed = await RefreshedSinceAsync(id, before.Refreshed, expectRefresh);
            // A refresh saves the view as well, so whether the request saved it shows only where no refresh follows.
            var saved = expectRefresh ? string.Empty : $", saved again {after.Saved != before.Saved}";
            recorder.Note($"{label}: same view {view.Id.Equals(id)}, name stored \"{after.Name}\"{saved}, refreshed {refreshed}");
        }

        void Id(string label, Guid actual, string key)
            => recorder.Note($"{label}: id from \"{key.Replace(adminN, "<user>", StringComparison.Ordinal).Replace(parentN, "<parent>", StringComparison.Ordinal).Replace(moviesN, "<movies library>", StringComparison.Ordinal)}\": {actual.Equals(manager.GetNewItemId(key, typeof(UserView)))}");

        recorder.Note("-- a user's views");
        var grouped = await AskAsync("grouped movies", () => manager.GetNamedView(admin, "Grouped Movies", CollectionType.movies, "grouped"), true);
        Id("grouped movies", grouped.Id, "38_namedview_" + adminN + "movies");
        recorder.Note($"grouped movies: id as the library structure computes it {grouped.Id.Equals(manager.GetNamedViewId(admin, Guid.Empty, CollectionType.movies))}, for the user {grouped.UserId.Equals(admin.Id)}, path ends in its id {grouped.Path.EndsWith(grouped.Id.ToString("N", CultureInfo.InvariantCulture), StringComparison.Ordinal)}");
        var specific = await AskAsync("user-specific folder", () => manager.GetNamedView(admin, "Own Folder", _parent, null, "own"), true);
        Id("user-specific folder", specific.Id, "38_namedview_" + adminN + parentN);
        await AgainAsync("grouped movies again", grouped.Id, () => manager.GetNamedView(admin, "Grouped Movies", CollectionType.movies, "grouped"), false);
        await AgainAsync("grouped movies under another name", grouped.Id, () => manager.GetNamedView(admin, "Movies, Grouped", CollectionType.movies, "grouped"), false);

        grouped = (UserView)manager.GetItemById(grouped.Id)!;
        grouped.DateLastRefreshed = DateTime.UtcNow.AddHours(-25);
        await grouped.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, token);
        await AgainAsync("grouped movies, refreshed a day ago", grouped.Id, () => manager.GetNamedView(admin, "Movies, Grouped", CollectionType.movies, "grouped"), true);

        var shown = await AskAsync("movies library folder", () => manager.GetNamedView(admin, "Movies Folder", moviesFolder.Id, CollectionType.movies, "movies"), true);
        Id("movies library folder", shown.Id, "38_namedview_" + adminN + moviesN + "movies");
        await AgainAsync("movies library folder again", shown.Id, () => manager.GetNamedView(admin, "Movies Folder", moviesFolder.Id, CollectionType.movies, "movies"), false);
        await moviesFolder.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, token);
        await AgainAsync("movies library folder, after the library was saved", shown.Id, () => manager.GetNamedView(admin, "Movies Folder", moviesFolder.Id, CollectionType.movies, "movies"), true);

        // The refresh queued for a new sub view inside a library does not complete (not within a
        // minute either), so it is given the short wait.
        recorder.Note("-- sub views");
        var sub = await AskAsync("sub view in the movies library, with type and unique id", () => manager.GetNamedView("Latest", moviesFolder.Id, CollectionType.movies, "latest", "unique"), false);
        Id("sub view in the movies library, with type and unique id", sub.Id, "37_namedview_" + moviesN + "movies" + "unique");
        var plain = await AskAsync("sub view without parent, type or unique id", () => manager.GetNamedView("Plain", Guid.Empty, null, "plain", string.Empty), true);
        Id("sub view without parent, type or unique id", plain.Id, "37_namedview_");
        var named = views.GetUserSubView(_parent, CollectionType.movies, "Favorites", "favorites");
        Id("sub view of the user view manager", named.Id, "37_namedview_" + parentN + "movies" + _parent + "subview" + "movies");
        await AgainAsync("sub view again", sub.Id, () => manager.GetNamedView("Latest", moviesFolder.Id, CollectionType.movies, "latest", "unique"), false);
        await AgainAsync("sub view under another name", sub.Id, () => manager.GetNamedView("Newest", moviesFolder.Id, CollectionType.movies, "latest", "unique"), false);

        recorder.Note("-- no name");
        try
        {
            manager.GetNamedView(string.Empty, _parent, CollectionType.movies, "none", "none");
            recorder.Note("sub view without a name: made");
        }
        catch (ArgumentException e)
        {
            recorder.Note($"sub view without a name: {e.GetType().Name}");
        }

        recorder.Verify(Suite, "flow-named-views");
    }
}
