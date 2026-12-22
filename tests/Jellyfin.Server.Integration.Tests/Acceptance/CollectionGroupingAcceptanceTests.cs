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
/// the server groups and filters the items in memory. It reads likes and resume points from the
/// library's own copies of its movies, which do not see a write made once the collection exists;
/// so they are set before the collection is made.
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

        // The likes and resume points are set before the collection is made: a listing of the
        // library reads them from the library's own copies of its movies, which miss a write made
        // after the collection (see the remarks).
        foreach (var movie in new[] { "Apple", "Berry", "Cherry" })
        {
            using (await client.PostAsync(new Uri($"/UserItems/{movies[movie]}/UserData?userId={user}", UriKind.Relative), new StringContent("{\"Likes\":true,\"PlaybackPositionTicks\":300000000}", Encoding.UTF8, "application/json"), token))
            {
            }
        }

        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        // The first collection would add the collections library, and the scan that starts could
        // save the collection without its movies: add the library, and let its scan end, first.
        await _factory.AddCollectionsLibraryAsync();
        var pair = JsonNode.Parse(await recorder.SendAsync(HttpMethod.Post, $"/Collections?name=Pair&ids={movies["Apple"]},{movies["Berry"]}"))!["Id"]!.GetValue<string>();
        await _factory.ScanLibraryAsync();
        var orchard = JsonNode.Parse(await client.GetStringAsync($"/Genres/Orchard?userId={user}", token))!["Id"]!.GetValue<string>();

        // Wait until the grouped listing shows the collection and the liked listing all three
        // movies, for at most thirty seconds.
        await GroupAsync(movies: true, shows: false);
        string grouped = string.Empty, liked = string.Empty;
        for (var attempt = 0; attempt < 300; attempt++)
        {
            await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
            grouped = await NamesAsync($"parentId={library}&recursive=false");
            liked = await NamesAsync($"parentId={library}&recursive=false&filters=Likes");
            if (grouped == "Basket, Cherry, Pair" && liked == "Apple, Berry, Cherry")
            {
                break;
            }

            await Task.Delay(100, token);
        }

        if (!(grouped == "Basket, Cherry, Pair" && liked == "Apple, Berry, Cherry"))
        {
            var boxSets = await NamesAsync("recursive=true&includeItemTypes=BoxSet");
            var members = await NamesAsync($"parentId={pair}");
            var collectionsView = string.Join(", ", JsonNode.Parse(await client.GetStringAsync($"/UserViews?userId={user}", token))!["Items"]!.AsArray().Select(v => $"{v!["Name"]}:{v["CollectionType"]}"));
            var config = JsonNode.Parse(await client.GetStringAsync("/System/Configuration", token))!;
            Assert.Fail($"After 30 s the library lists [{grouped}] and liked [{liked}]; box sets [{boxSets}], Pair holds [{members}], views [{collectionsView}], grouping movies {config["EnableGroupingMoviesIntoCollections"]}, ungrouped listing [{await NamesAsync($"parentId={library}&recursive=false&collapseBoxSetItems=true")}]");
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
