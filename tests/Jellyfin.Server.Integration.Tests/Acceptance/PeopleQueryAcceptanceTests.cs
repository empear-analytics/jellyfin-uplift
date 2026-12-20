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
/// Listing people with each filter /Persons takes: by kind of credit and without one, by name
/// (starting with, before, from), favourites, those in one item or one library, paged, and for a
/// user who may see only the movies; and the directors suggestions are drawn from.
/// </summary>
public sealed class PeopleQueryAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "PeopleQuery";

    private readonly AcceptanceApplicationFactory _factory;

    public PeopleQueryAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task PeopleQuery_MatchesRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        OfflineLibraries.DisableRemoteFetchers(_factory);
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "peoplequery-" + Path.GetFileName(_factory.Root));

        var movies = Path.Combine(root, "movies");
        OfflineLibraries.Write(movies, "People One (2001)/People One (2001).mkv");
        OfflineLibraries.Write(movies, "People One (2001)/People One (2001).nfo", "<movie><title>People One</title><year>2001</year><actor><name>Alma Actor</name><role>Lead</role></actor><actor><name>Carl Cast</name><role>Second</role></actor><director>Dora Director</director><credits>Wes Writer</credits></movie>");
        OfflineLibraries.Write(movies, "People Two (2002)/People Two (2002).mkv");
        OfflineLibraries.Write(movies, "People Two (2002)/People Two (2002).nfo", "<movie><title>People Two</title><year>2002</year><actor><name>Alma Actor</name><role>Lead</role></actor><director>Dora Director</director><actor><name>Ziggy Zed</name><role>Extra</role><type>GuestStar</type></actor></movie>");
        await OfflineLibraries.AddAsync(_factory, client, "People Movies", "movies", movies);

        var shows = Path.Combine(root, "shows");
        OfflineLibraries.Write(shows, "People Show/tvshow.nfo", "<tvshow><title>People Show</title><actor><name>Sam Show</name><role>Host</role></actor><actor><name>Alma Actor</name><role>Guest</role></actor></tvshow>");
        OfflineLibraries.Write(shows, "People Show/Season 1/People Show S01E01.mkv");
        await OfflineLibraries.AddAsync(_factory, client, "People Shows", "tvshows", shows);
        await _factory.ScanLibraryAsync();

        var libraries = JsonNode.Parse(await client.GetStringAsync("/Library/VirtualFolders", token))!.AsArray();
        string Library(string name) => libraries.First(l => l!["Name"]!.GetValue<string>() == name)!["ItemId"]!.GetValue<string>();
        var movie = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie&searchTerm=People%20Two", token))!["Items"]![0]!["Id"]!.GetValue<string>();

        // A user who may see only the movies.
        string limited;
        using (var response = await client.PostAsync(new Uri("/Users/New", UriKind.Relative), new StringContent("""{"Name":"People Limited","Password":"limited-secret"}""", Encoding.UTF8, "application/json"), token))
        {
            limited = JsonNode.Parse(await response.Content.ReadAsStringAsync(token))!["Id"]!.GetValue<string>();
        }

        var policy = JsonNode.Parse(await client.GetStringAsync($"/Users/{limited}", token))!["Policy"]!.AsObject();
        policy["EnableAllFolders"] = false;
        policy["EnabledFolders"] = new JsonArray(Library("People Movies"));
        using (await client.PostAsync(new Uri($"/Users/{limited}/Policy", UriKind.Relative), new StringContent(policy.ToJsonString(), Encoding.UTF8, "application/json"), token))
        {
        }

        async Task NoteAsync(string title, string query)
        {
            var result = JsonNode.Parse(await client.GetStringAsync($"/Persons?{query}", token))!;
            var names = result["Items"]!.AsArray().Select(p => p!["Name"]!.GetValue<string>());
            recorder.Note($"{title}: {string.Join(", ", names)} (of {result["TotalRecordCount"]})");
        }

        await NoteAsync("everyone", $"userId={user}");
        await NoteAsync("no user", string.Empty);
        await NoteAsync("actors", $"userId={user}&personTypes=Actor");
        await NoteAsync("not actors", $"userId={user}&excludePersonTypes=Actor");
        await NoteAsync("directors and writers", $"userId={user}&personTypes=Director,Writer");
        await NoteAsync("starting with d", $"userId={user}&nameStartsWith=d");
        await NoteAsync("starting with D", $"userId={user}&nameStartsWith=D");
        await NoteAsync("before C", $"userId={user}&nameLessThan=C");
        await NoteAsync("from S", $"userId={user}&nameStartsWithOrGreater=S");
        await NoteAsync("searching cast", $"userId={user}&searchTerm=cast");
        await NoteAsync("in People Two", $"userId={user}&appearsInItemId={movie}");
        await NoteAsync("in the shows", $"userId={user}&parentId={Library("People Shows")}");
        await NoteAsync("second and third", $"userId={user}&startIndex=1&limit=2");
        await NoteAsync("for the user who sees only the movies", $"userId={limited}");

        var dora = JsonNode.Parse(await client.GetStringAsync($"/Persons?userId={user}&searchTerm=Dora", token))!["Items"]![0]!["Id"]!.GetValue<string>();
        using (var response = await client.PostAsync(new Uri($"/UserFavoriteItems/{dora}?userId={user}", UriKind.Relative), null, token))
        {
            recorder.Note($"Dora Director made a favourite: {(int)response.StatusCode}");
        }

        await NoteAsync("favourites", $"userId={user}&isFavorite=true");
        await NoteAsync("not favourites", $"userId={user}&isFavorite=false");
        await NoteAsync("favourites by filter", $"userId={user}&filters=IsFavorite");

        // Suggestions draw on the directors of the movies watched last.
        foreach (var id in JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie", token))!["Items"]!.AsArray().Select(m => m!["Id"]!.GetValue<string>()))
        {
            using (await client.PostAsync(new Uri($"/UserPlayedItems/{id}?userId={user}", UriKind.Relative), null, token))
            {
            }
        }

        var suggestions = JsonNode.Parse(await client.GetStringAsync($"/Movies/Recommendations?userId={user}&categoryLimit=10&itemLimit=10", token))!.AsArray();
        recorder.Note("recommendation categories: " + string.Join(", ", suggestions.Select(s => $"{s!["RecommendationType"]} {s["BaselineItemName"]}").Order(StringComparer.Ordinal)));

        recorder.Verify(Suite, "flow-people-query");
    }
}
