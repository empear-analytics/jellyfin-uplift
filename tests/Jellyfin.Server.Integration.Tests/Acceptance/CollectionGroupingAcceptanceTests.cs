using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// When a library listing shows a collection in place of the movies it holds: with movies grouped
/// into collections, under each filter that keeps the movies apart (favorite or liked, liked,
/// resumable, genre names and ids, image types, HD and 4K), when the client asks not to group,
/// inside the collection itself, and with movies and shows both grouped.
/// </summary>
/// <remarks>
/// The files are not real media. The listing is of the library itself, without recursion, where
/// the server groups the items in memory.
/// </remarks>
public sealed class CollectionGroupingAcceptanceTests : IClassFixture<CollectionGroupingAcceptanceTests.CollectionGroupingFactory>
{
    private const string Suite = "CollectionGrouping";

    private readonly CollectionGroupingFactory _factory;

    public CollectionGroupingAcceptanceTests(CollectionGroupingFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task CollectionGrouping_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "collectiongrouping-" + Path.GetFileName(_factory.Root));
        foreach (var name in new[] { "Apple (2001)", "Berry (2002)", "Cherry (2003)" })
        {
            OfflineLibraries.Write(root, $"{name}/{name}.mkv");
            OfflineLibraries.Write(root, $"{name}/movie.nfo", $"<movie><title>{name[..^7]}</title><genre>Orchard</genre></movie>");
            OfflineLibraries.Write(root, $"{name}/poster.jpg", [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0xFF, 0xD9]);
        }

        OfflineLibraries.Write(root, "Basket/Inner (2005)/Inner (2005).mkv");
        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Grouped Movies", "movies", root);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var library = JsonNode.Parse(await client.GetStringAsync($"/UserViews?userId={user}", token))!["Items"]!.AsArray().First(v => v!["Name"]!.ToString() == "Grouped Movies")!["Id"]!.GetValue<string>();
        var movies = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&parentId={library}&recursive=true&includeItemTypes=Movie&enableImages=false", token))!["Items"]!.AsArray()
            .ToDictionary(m => m!["Name"]!.GetValue<string>(), m => m!["Id"]!.GetValue<string>());
        var pair = JsonNode.Parse(await recorder.SendAsync(HttpMethod.Post, $"/Collections?name=Pair&ids={movies["Apple"]},{movies["Berry"]}"))!["Id"]!.GetValue<string>();
        for (var attempt = 0; attempt < 300 && await NamesAsync($"parentId={pair}") != "Apple, Berry"; attempt++)
        {
            await Task.Delay(100, token);
        }

        foreach (var movie in new[] { "Apple", "Berry", "Cherry" })
        {
            using (await client.PostAsync(new Uri($"/UserItems/{movies[movie]}/Rating?userId={user}&likes=true", UriKind.Relative), null, token))
            using (await client.PostAsync(new Uri($"/UserItems/{movies[movie]}/UserData?userId={user}", UriKind.Relative), new StringContent("{\"PlaybackPositionTicks\":300000000}", Encoding.UTF8, "application/json"), token))
            {
            }
        }

        var orchard = JsonNode.Parse(await client.GetStringAsync($"/Genres/Orchard?userId={user}", token))!["Id"]!.GetValue<string>();

        // The collection reaches the listing once the collections library holding it is scanned:
        // scan, then wait until the grouped listing shows it, for at most thirty seconds.
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
        await GroupAsync(movies: true, shows: false);
        for (var attempt = 0; attempt < 300 && !(await NamesAsync($"parentId={library}&recursive=false")).Contains("Pair", StringComparison.Ordinal); attempt++)
        {
            await Task.Delay(100, token);
        }

        await ListAsync("everything", string.Empty);
        await ListAsync("favorite or liked", "filters=IsFavoriteOrLikes");
        await ListAsync("liked", "filters=Likes");
        await ListAsync("resumable", "filters=IsResumable");
        await ListAsync("genre Orchard by name", "genres=Orchard");
        await ListAsync("genre Orchard by id", $"genreIds={orchard}");
        await ListAsync("with a poster", "imageTypes=Primary");
        await ListAsync("not HD", "isHd=false");
        await ListAsync("not 4K", "is4K=false");
        await ListAsync("the client asks not to group", "collapseBoxSetItems=false");
        await ListAsync("the client asks to group", "collapseBoxSetItems=true");
        recorder.Note($"inside the collection: [{await NamesAsync($"parentId={pair}&recursive=false")}]");

        await GroupAsync(movies: true, shows: true);
        await ListAsync("everything", string.Empty);
        await ListAsync("everything, in the server's order", string.Empty, sorted: false);

        await GroupAsync(movies: false, shows: false);
        await ListAsync("everything", string.Empty);

        recorder.Verify(Suite, "collection-grouping");

        async Task GroupAsync(bool movies, bool shows)
        {
            var configuration = JsonNode.Parse(await client.GetStringAsync("/System/Configuration", token))!.AsObject();
            configuration["EnableGroupingMoviesIntoCollections"] = movies;
            configuration["EnableGroupingShowsIntoCollections"] = shows;
            using var content = new StringContent(configuration.ToJsonString(), Encoding.UTF8, "application/json");
            using var response = await client.PostAsync(new Uri("/System/Configuration", UriKind.Relative), content, token);
            recorder.Note($"-- movies {(movies ? string.Empty : "not ")}grouped, shows {(shows ? string.Empty : "not ")}grouped: {(int)response.StatusCode}");
        }

        async Task<string> NamesAsync(string query, bool sorted = true)
            => string.Join(", ", JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&{query}{(sorted ? "&sortBy=SortName" : string.Empty)}&enableImages=false", token))!["Items"]!.AsArray().Select(i => i!["Name"]!.ToString()));

        async Task ListAsync(string title, string filter, bool sorted = true)
            => recorder.Note($"{title}: [{await NamesAsync($"parentId={library}&recursive=false&{filter}", sorted)}]");
    }

#pragma warning disable CA1034 // Nested types should not be visible: the fixture belongs to this suite alone.
    /// <summary>
    /// The acceptance server of this suite alone, as it changes how the server groups movies.
    /// </summary>
    public sealed class CollectionGroupingFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034
}
