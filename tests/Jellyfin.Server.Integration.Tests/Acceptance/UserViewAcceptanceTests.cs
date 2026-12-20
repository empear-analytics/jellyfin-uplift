using System;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Acceptance tests for the views a user browses: the preset views of the movie and TV
/// libraries with their sub views (continue watching, latest, favorites, genres, collections, next
/// up), libraries grouped into one view, and the folder view.
/// </summary>
/// <remarks>
/// A class of its own, on the shared library, with user data and a collection of its own. Set
/// JELLYFIN_ACCEPTANCE_RECORD=1 to (re)record.
/// </remarks>
[TestCaseOrderer(typeof(OrdinalTestCaseOrderer))]
public sealed class UserViewAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "UserViews";

    private const string Fields = "fields=SortName,ChildCount,DisplayPreferencesId&enableImages=false";

    private static readonly SemaphoreSlim _lock = new(1, 1);
    private static readonly System.Collections.Generic.HashSet<AcceptanceApplicationFactory> _prepared = [];

    private readonly AcceptanceApplicationFactory _factory;

    public UserViewAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task PresetViews_MatchRecording()
    {
        var library = await PrepareAsync();
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client) { MaskEtags = true };
        var user = library.UserId.ToString("N");

        var views = await recorder.SendAsync(HttpMethod.Get, $"/UserViews?userId={user}&presetViews=movies,tvshows&{Fields}");
        foreach (var view in Items(views).Where(v => v["CollectionType"]?.ToString() is "movies" or "tvshows"))
        {
            recorder.Note($"-- the {view["Name"]} view and its sub views");
            await WalkAsync(recorder, user, view["Id"]!.ToString(), 2);
            await recorder.SendAsync(HttpMethod.Get, $"/Items?userId={user}&parentId={view["Id"]}&recursive=true&sortBy=SortName&{Fields}");
        }

        recorder.Verify(Suite, "flow-preset-views");
    }

    [Fact]
    public async Task SubViewFilters_MatchRecording()
    {
        var library = await PrepareAsync();
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client) { MaskEtags = true };
        var user = library.UserId.ToString("N");

        var views = Items(JsonNode.Parse(await client.GetStringAsync($"/UserViews?userId={user}&presetViews=movies,tvshows", TestContext.Current.CancellationToken))!);
        async Task<string> Sub(string viewType, string subType)
        {
            var view = views.First(v => v["CollectionType"]?.ToString() == viewType)["Id"]!.ToString();
            var subs = Items(JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&parentId={view}", TestContext.Current.CancellationToken))!);
            return subs.First(s => s["CollectionType"]?.ToString() == subType)["Id"]!.ToString();
        }

        var movies = await Sub("movies", "moviemovies");
        foreach (var query in new[]
        {
            "filters=IsFavorite", "filters=IsPlayed", "filters=IsUnplayed", "filters=IsResumable", "filters=Likes", "filters=Dislikes",
            "isFavorite=true", "isPlayed=false", "years=2001,2003", "genres=Drama", "studios=Studio%20One", "officialRatings=PG-13",
            "minCommunityRating=1", "hasOverview=false", "is4K=true", "isHd=true", "sortBy=ProductionYear&sortOrder=Descending",
            "sortBy=DateCreated&sortOrder=Descending&startIndex=1&limit=2", "nameStartsWith=M", "searchTerm=Movie", "mediaTypes=Video"
        })
        {
            await recorder.SendAsync(HttpMethod.Get, $"/Items?userId={user}&parentId={movies}&{query}&sortBy=SortName&{Fields}");
        }

        foreach (var sub in new[] { "tvshowseries", "tvfavoriteseries", "tvfavoriteepisodes", "tvresume", "tvlatest", "tvnextup", "tvgenres" })
        {
            var id = await Sub("tvshows", sub);
            await recorder.SendAsync(HttpMethod.Get, $"/Items?userId={user}&parentId={id}&startIndex=0&limit=1&{Fields}");
            await recorder.SendAsync(HttpMethod.Get, $"/Items?userId={user}&parentId={id}&isPlayed=false&{Fields}");
        }

        recorder.Verify(Suite, "flow-sub-view-filters");
    }

    [Fact]
    public async Task GroupedAndFolderViews_MatchRecording()
    {
        var library = await PrepareAsync();
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client) { MaskEtags = true };
        var user = library.UserId.ToString("N");

        recorder.Note("-- the movie and TV libraries grouped with the mixed one, into one view each");
        var configuration = JsonNode.Parse(await client.GetStringAsync($"/Users/{user}", TestContext.Current.CancellationToken))!["Configuration"]!.AsObject();
        var mixed = Items(JsonNode.Parse(await client.GetStringAsync($"/UserViews?userId={user}", TestContext.Current.CancellationToken))).First(v => v["Name"]?.ToString() == "mixed")["Id"]!.ToString();
        var grouped = configuration.DeepClone().AsObject();
        grouped["GroupedFolders"] = new JsonArray(library.Folders["movies"].Id.ToString("N"), library.Folders["tvshows"].Id.ToString("N"), mixed);
        await recorder.SendAsync(HttpMethod.Post, $"/Users/Configuration?userId={user}", grouped.ToJsonString());
        var views = await recorder.SendAsync(HttpMethod.Get, $"/UserViews?userId={user}&{Fields}");
        foreach (var view in Items(views).Where(v => v["Type"]?.ToString() == "UserView"))
        {
            await WalkAsync(recorder, user, view["Id"]!.ToString(), 1);
        }

        await recorder.SendAsync(HttpMethod.Get, $"/UserViews/GroupingOptions?userId={user}");
        await recorder.SendAsync(HttpMethod.Post, $"/Users/Configuration?userId={user}", configuration.ToJsonString());

        recorder.Note("-- the folder view");
        var system = JsonNode.Parse(await client.GetStringAsync("/System/Configuration", TestContext.Current.CancellationToken))!.AsObject();
        var folders = system.DeepClone().AsObject();
        folders["EnableFolderView"] = true;
        await recorder.SendAsync(HttpMethod.Post, "/System/Configuration", folders.ToJsonString());
        views = await recorder.SendAsync(HttpMethod.Get, $"/UserViews?userId={user}&{Fields}");
        var folderView = Items(views).First(v => v["CollectionType"]?.ToString() == "folders")["Id"]!.ToString();
        await recorder.SendAsync(HttpMethod.Get, $"/Items?userId={user}&parentId={folderView}&sortBy=SortName&{Fields}");
        await recorder.SendAsync(HttpMethod.Get, $"/Items?userId={user}&parentId={folderView}&recursive=true&includeItemTypes=Movie&sortBy=SortName&{Fields}");
        await recorder.SendAsync(HttpMethod.Post, "/System/Configuration", system.ToJsonString());
        await recorder.SendAsync(HttpMethod.Get, $"/UserViews?userId={user}&includeHidden=true&includeExternalContent=true&{Fields}");

        recorder.Verify(Suite, "flow-grouped-and-folder-views");
    }

    private static JsonObject[] Items(string body)
        => Items(JsonNode.Parse(body));

    private static JsonObject[] Items(JsonNode? node)
        => [.. (node?["Items"] as JsonArray ?? []).OfType<JsonObject>()];

    /// <summary>
    /// Lists the items of a view, and, to the given depth, the items of each view among them.
    /// </summary>
    private static async Task WalkAsync(HttpRecorder recorder, string user, string view, int depth)
    {
        var items = await recorder.SendAsync(HttpMethod.Get, $"/Items?userId={user}&parentId={view}&sortBy=SortName&{Fields}");
        if (depth == 0)
        {
            return;
        }

        foreach (var item in Items(items).Where(i => i["Type"]?.ToString() is "UserView" or "Genre" or "BoxSet"))
        {
            await WalkAsync(recorder, user, item["Id"]!.ToString(), depth - 1);
        }
    }

    /// <summary>
    /// Gives the shared library user data and a collection, once per server.
    /// </summary>
    private async Task<AcceptanceLibrary> PrepareAsync()
    {
        var library = await AcceptanceLibrary.GetAsync(_factory);
        await _lock.WaitAsync(TestContext.Current.CancellationToken);
        try
        {
            if (!_prepared.Add(_factory))
            {
                return library;
            }

            using var client = await _factory.CreateAuthenticatedClientAsync();
            async Task Send(HttpMethod method, string url)
            {
                using var request = new HttpRequestMessage(method, url);
                using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
                response.EnsureSuccessStatusCode();
            }

            var movies = library.Movies;
            var episodes = library.Episodes;
            await Send(HttpMethod.Post, $"/UserFavoriteItems/{movies[0].Id}");
            await Send(HttpMethod.Post, $"/UserFavoriteItems/{library.Series.Id}");
            await Send(HttpMethod.Post, $"/UserFavoriteItems/{episodes[1].Id}");
            await Send(HttpMethod.Post, $"/UserPlayedItems/{movies[1].Id}?datePlayed=2026-02-01T00:00:00Z");
            await Send(HttpMethod.Post, $"/UserPlayedItems/{episodes[0].Id}?datePlayed=2026-02-02T00:00:00Z");
            await Send(HttpMethod.Post, $"/UserItems/{movies[2].Id}/Rating?likes=true");
            await Send(HttpMethod.Post, $"/UserItems/{movies[3].Id}/Rating?likes=false");
            foreach (var (item, ticks) in new[] { (movies[4].Id, 6000000000L), (episodes[1].Id, 3000000000L) })
            {
                await Send(HttpMethod.Post, $"/PlayingItems/{item}");
                await Send(HttpMethod.Delete, $"/PlayingItems/{item}?positionTicks={ticks}");
            }

            await Send(HttpMethod.Post, $"/Collections?name=View%20Set&ids={movies[0].Id},{movies[1].Id}");
            return library;
        }
        finally
        {
            _lock.Release();
        }
    }
}
