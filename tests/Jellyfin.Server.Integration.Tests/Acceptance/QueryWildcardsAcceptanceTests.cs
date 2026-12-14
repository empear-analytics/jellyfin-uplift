using System;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Searches whose terms hold the characters a database pattern gives a meaning to (%, _, [, ],
/// ^), for items and for people, beside plain terms; and the collections and playlists of one
/// library, asked for with the library as parent. Recorded: the names each query returns.
/// </summary>
/// <remarks>
/// A class of its own, on the shared acceptance library; people are given to a movie over HTTP.
/// The collections library, which the collection would add with a scan in the background, is added
/// and scanned first.
/// </remarks>
public sealed class QueryWildcardsAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "QueryWildcards";

    private readonly AcceptanceApplicationFactory _factory;

    public QueryWildcardsAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task QueryWildcards_MatchRecording()
    {
        var library = await AcceptanceLibrary.GetAsync(_factory);
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = library.UserId.ToString("N");

        // People for the person searches.
        var movie = library.Movies[0].Id.ToString("N");
        var dto = JsonNode.Parse(await client.GetStringAsync($"/Items/{movie}?userId={user}", token))!.AsObject();
        dto["People"] = new JsonArray(
            new JsonObject { ["Name"] = "Ann Actor", ["Type"] = "Actor" },
            new JsonObject { ["Name"] = "Anne Actress", ["Type"] = "Actor" },
            new JsonObject { ["Name"] = "Bob Builder", ["Type"] = "Director" });
        await _factory.WhileRefreshingAsync(async () =>
        {
            using var response = await client.PostAsync(new Uri($"/Items/{movie}", UriKind.Relative), new StringContent(dto.ToJsonString(), Encoding.UTF8, "application/json"), token);
            recorder.Note($"people given: {(int)response.StatusCode}");
        });

        async Task<string> NamesAsync(string url)
        {
            var items = JsonNode.Parse(await client.GetStringAsync(url, token))!["Items"]!.AsArray();
            return string.Join(", ", items.Select(i => i!["Name"]!.GetValue<string>()).Order(StringComparer.Ordinal));
        }

        recorder.Note("-- items");
        foreach (var term in new[] { "Movie 1", "Movie_1", "Mov%2", "Movie [12]", "Movie [^1]", "M_v" })
        {
            recorder.Note($"\"{term}\": [{await NamesAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie&searchTerm={Uri.EscapeDataString(term)}")}]");
        }

        recorder.Note("-- people");
        foreach (var term in new[] { "Ann", "An_ Act", "Act%ss", "Bob", "[AB]", "_" })
        {
            recorder.Note($"\"{term}\": [{await NamesAsync($"/Persons?userId={user}&searchTerm={Uri.EscapeDataString(term)}")}]");
        }

        // A collection of two movies, and a playlist with a movie and a track. The collection would
        // add the collections library, and the scan that starts could save the playlist without its
        // items, so that no library lists it: add the library, and let its scan end, first.
        await _factory.AddCollectionsLibraryAsync();
        using (var created = await client.PostAsync(new Uri($"/Collections?name=Pair&ids={library.Movies[0].Id:N},{library.Movies[1].Id:N}", UriKind.Relative), null, token))
        {
            recorder.Note($"collection made: {(int)created.StatusCode}");
        }

        using (var created = await client.PostAsync(new Uri("/Playlists", UriKind.Relative), new StringContent(JsonSerializer.Serialize(new { Name = "Mixed", Ids = new[] { library.Movies[2].Id, library.Tracks[0].Id }, UserId = library.UserId }), Encoding.UTF8, "application/json"), token))
        {
            recorder.Note($"playlist made: {(int)created.StatusCode}");
        }

        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        recorder.Note("-- collections and playlists by library");
        foreach (var folder in new[] { "movies", "tvshows", "music" })
        {
            var parent = library.Folders[folder].Id.ToString("N");
            foreach (var type in new[] { "BoxSet", "Playlist" })
            {
                recorder.Note($"{type} in {folder}: [{await NamesAsync($"/Items?userId={user}&parentId={parent}&includeItemTypes={type}&recursive=true")}]");
            }
        }

        recorder.Verify(Suite, "flow-query-wildcards");
    }
}
