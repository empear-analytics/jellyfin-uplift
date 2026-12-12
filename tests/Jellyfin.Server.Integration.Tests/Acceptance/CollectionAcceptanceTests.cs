using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using MediaBrowser.Controller.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Acceptance tests for collections: creating them, asking which collections hold an item,
/// listing a library with movies and shows collapsed into their collections (by the query, by the
/// server's grouping settings, and not when a filter is in use), removing items from a collection,
/// and adding to or removing from a collection or an item that does not exist.
/// </summary>
/// <remarks>
/// Collapsing follows server settings, so this class runs a server of its own and changes them
/// freely. Set JELLYFIN_ACCEPTANCE_RECORD=1 to (re)record.
/// </remarks>
public sealed class CollectionAcceptanceTests : IClassFixture<CollectionAcceptanceTests.CollectionFactory>
{
    private const string Suite = "Collections";

    private const string Unknown = "0badc0de000040008000000000000001";

    private static readonly string[] _media =
    [
        "movies/Alpha (2001)/Alpha (2001).mkv",
        "movies/Bravo (2002)/Bravo (2002).mkv",
        "movies/Charlie (2003)/Charlie (2003).mkv",
        "movies/Delta (2004)/Delta (2004).mkv",
        "shows/Show X/Season 01/Show X S01E01.mkv",
        "shows/Show Y/Season 01/Show Y S01E01.mkv"
    ];

    private readonly CollectionFactory _factory;

    public CollectionAcceptanceTests(CollectionFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Collections_MatchRecording()
    {
        var token = TestContext.Current.CancellationToken;
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "collections-" + Path.GetFileName(_factory.Root));
        foreach (var file in _media)
        {
            OfflineLibraries.Write(root, file);
        }

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Collection Movies", "movies", Path.Combine(root, "movies"));
        await OfflineLibraries.AddAsync(_factory, client, "Collection Shows", "tvshows", Path.Combine(root, "shows"));
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var folders = JsonNode.Parse(await client.GetStringAsync("/Library/VirtualFolders", token))!.AsArray();
        string Library(string name) => folders.First(f => f!["Name"]!.GetValue<string>() == name)!["ItemId"]!.GetValue<string>();
        var movies = Library("Collection Movies");
        var shows = Library("Collection Shows");
        // Keyed by file or folder name without the year, whatever names the scan gave them.
        var items = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie,Series&fields=Path", token))!["Items"]!.AsArray()
            .ToDictionary(i => Path.GetFileNameWithoutExtension(i!["Path"]!.GetValue<string>()).Split(" (")[0], i => i!["Id"]!.GetValue<string>(), StringComparer.Ordinal);
        recorder.Note("items: " + string.Join(", ", items.Keys.Order(StringComparer.Ordinal)));

        async Task<string> CreateAsync(string name, string ids)
        {
            var body = await recorder.SendAsync(HttpMethod.Post, $"/Collections?name={Uri.EscapeDataString(name)}&ids={ids}");
            return JsonNode.Parse(body)!["Id"]!.GetValue<string>();
        }

        // Created empty and filled once their refreshes have settled: a collection created with
        // items while the first one is still setting up the collections library sometimes ends up
        // empty, its items replaced by the refresh that read its saved metadata.
        recorder.Note("-- three collections, created empty, then filled");
        var pair = await CreateAsync("Pair", string.Empty);
        var mixed = await CreateAsync("Mixed", string.Empty);
        await CreateAsync("Empty", string.Empty);
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
        await recorder.SendAsync(HttpMethod.Post, $"/Collections/{pair}/Items?ids={items["Alpha"]},{items["Bravo"]}");
        await recorder.SendAsync(HttpMethod.Post, $"/Collections/{mixed}/Items?ids={items["Alpha"]},{items["Show X"]}");
        await recorder.SendAsync(HttpMethod.Post, $"/Collections/{mixed}/Items?ids={items["Alpha"]}");

        // Adding queues a refresh of the collection, and until it has run a read can miss items.
        // The collections' items and the index of which collections hold an item are written
        // apart, so both are waited for.
        async Task<int> CountAsync(string collection)
            => JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&parentId={collection}", token))!["TotalRecordCount"]!.GetValue<int>();
        async Task<int> HoldersAsync(string item)
            => JsonNode.Parse(await client.GetStringAsync($"/Items/{items[item]}/Collections?userId={user}", token))!["TotalRecordCount"]!.GetValue<int>();
        // A refresh queued when a collection was created can still run after the add, reload the
        // collection's saved metadata (no items yet) and empty it again. Adding again is harmless,
        // as items already in a collection are skipped, so the add is repeated until it holds.
        async Task EnsureHeldAsync()
        {
            for (var attempt = 0; attempt < 100; attempt++)
            {
                await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
                if (await CountAsync(pair) == 2 && await CountAsync(mixed) == 2 && await HoldersAsync("Alpha") == 2 && await HoldersAsync("Bravo") == 1 && await HoldersAsync("Show X") == 1)
                {
                    break;
                }

                await Task.Delay(100, token);
                if (attempt % 10 == 9)
                {
                    (await client.PostAsync($"/Collections/{pair}/Items?ids={items["Alpha"]},{items["Bravo"]}", null, token)).EnsureSuccessStatusCode();
                    (await client.PostAsync($"/Collections/{mixed}/Items?ids={items["Alpha"]},{items["Show X"]}", null, token)).EnsureSuccessStatusCode();
                }
            }
        }

        await EnsureHeldAsync();

        async Task ListAsync(string title, string query)
        {
            var body = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&sortBy=SortName&{query}", token))!;
            var names = body["Items"]!.AsArray().Select(i => $"{i!["Name"]} ({i["Type"]})");
            recorder.Note($"-- {title} (total {body["TotalRecordCount"]}): {string.Join(", ", names)}");
        }

        recorder.Note("-- which collections hold an item");
        await NoteCollectionsAsync("Alpha", $"/Items/{items["Alpha"]}/Collections?userId={user}");
        await NoteCollectionsAsync("Alpha, second page of one", $"/Items/{items["Alpha"]}/Collections?userId={user}&startIndex=1&limit=1");
        await NoteCollectionsAsync("Charlie", $"/Items/{items["Charlie"]}/Collections?userId={user}");
        await NoteCollectionsAsync("Show X", $"/Items/{items["Show X"]}/Collections?userId={user}");
        await recorder.SendAsync(HttpMethod.Get, $"/Items/{Unknown}/Collections?userId={user}");

        var configuration = _factory.Services.GetRequiredService<IServerConfigurationManager>().Configuration;
        try
        {
            foreach (var (groupMovies, groupShows) in new[] { (false, false), (true, false), (false, true), (true, true) })
            {
                configuration.EnableGroupingMoviesIntoCollections = groupMovies;
                configuration.EnableGroupingShowsIntoCollections = groupShows;
                var setting = $"movies grouped {groupMovies}, shows grouped {groupShows}";

                // The race above can also empty a collection later on, so the collections are
                // checked again before each setting is listed.
                await EnsureHeldAsync();
                await ListAsync($"movies, {setting}", $"parentId={movies}");
                await ListAsync($"shows, {setting}", $"parentId={shows}");
                await ListAsync($"movies asking to collapse, {setting}", $"parentId={movies}&collapseBoxSetItems=true");
                await ListAsync($"movies asking not to collapse, {setting}", $"parentId={movies}&collapseBoxSetItems=false");
                await ListAsync($"movies asking to collapse, with a filter, {setting}", $"parentId={movies}&collapseBoxSetItems=true&isFavorite=false");
            }
        }
        finally
        {
            configuration.EnableGroupingMoviesIntoCollections = false;
            configuration.EnableGroupingShowsIntoCollections = false;
        }

        recorder.Note("-- removing Alpha and Charlie (never in it) from Pair");
        await recorder.SendAsync(HttpMethod.Delete, $"/Collections/{pair}/Items?ids={items["Alpha"]},{items["Charlie"]}");
        // The same race can follow a removal and drop Bravo as well (a finding); the removal and,
        // if need be, Bravo's place are repeated until Pair holds only Bravo.
        for (var attempt = 0; attempt < 100 && (await CountAsync(pair) != 1 || await HoldersAsync("Alpha") != 1 || await HoldersAsync("Bravo") != 1); attempt++)
        {
            await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
            await Task.Delay(100, token);
            if (attempt % 10 == 9)
            {
                (await client.DeleteAsync($"/Collections/{pair}/Items?ids={items["Alpha"]}", token)).EnsureSuccessStatusCode();
                (await client.PostAsync($"/Collections/{pair}/Items?ids={items["Bravo"]}", null, token)).EnsureSuccessStatusCode();
            }
        }

        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
        await ListAsync("in Pair", $"parentId={pair}");
        await NoteCollectionsAsync("Alpha", $"/Items/{items["Alpha"]}/Collections?userId={user}");

        recorder.Note("-- removing only items that are not in Mixed");
        await recorder.SendAsync(HttpMethod.Delete, $"/Collections/{mixed}/Items?ids={items["Delta"]}");
        await ListAsync("in Mixed", $"parentId={mixed}");

        recorder.Note("-- collections and items that do not exist");
        await recorder.SendAsync(HttpMethod.Post, $"/Collections/{pair}/Items?ids={Unknown}");
        await recorder.SendAsync(HttpMethod.Post, $"/Collections/{Unknown}/Items?ids={items["Charlie"]}");
        await recorder.SendAsync(HttpMethod.Delete, $"/Collections/{Unknown}/Items?ids={items["Bravo"]}");
        await recorder.SendAsync(HttpMethod.Post, $"/Collections/{items["Charlie"]}/Items?ids={items["Delta"]}");

        recorder.Verify(Suite, "flow-collections");

        async Task NoteCollectionsAsync(string title, string url)
        {
            var body = JsonNode.Parse(await client.GetStringAsync(url, token))!;
            var names = (body["Items"]?.AsArray() ?? []).Select(i => i!["Name"]!.GetValue<string>());
            recorder.Note($"{title}: {string.Join(", ", names)} (total {body["TotalRecordCount"]})");
        }
    }

#pragma warning disable CA1034 // The suite's xUnit class fixture; nested to keep it with its only user
    /// <summary>
    /// A server of its own, so that its grouping settings and collections touch no other suite.
    /// </summary>
    public sealed class CollectionFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034
}
