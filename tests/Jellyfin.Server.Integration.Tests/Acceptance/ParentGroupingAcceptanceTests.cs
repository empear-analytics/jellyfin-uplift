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
/// Where a listing of everything below an item shows a collection in place of the episode or the
/// song it holds: below a show, a season, an artist, an album and each library, for a user and for
/// an API key without a user, with nothing grouped into collections and with movies and shows both
/// grouped.
/// </summary>
/// <remarks>
/// The files are not real media. A collection may hold any item, so one holds the show's first
/// episode and another the album's first song.
/// </remarks>
public sealed class ParentGroupingAcceptanceTests : IClassFixture<ParentGroupingAcceptanceTests.ParentGroupingFactory>
{
    private const string Suite = "ParentGrouping";

    private readonly ParentGroupingFactory _factory;

    public ParentGroupingAcceptanceTests(ParentGroupingFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ParentGrouping_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "parentgrouping-" + Path.GetFileName(_factory.Root));
        var shows = Path.Combine(root, "shows");
        var music = Path.Combine(root, "music");
        OfflineLibraries.Write(shows, "Parent Show/Season 1/Parent Show S01E01.mkv");
        OfflineLibraries.Write(shows, "Parent Show/Season 1/Parent Show S01E02.mkv");
        OfflineLibraries.Write(shows, "Parent Show/Season 2/Parent Show S02E01.mkv");
        foreach (var (file, title, number) in new[] { ("01 - First Song.flac", "First Song", "1"), ("02 - Second Song.flac", "Second Song", "2") })
        {
            OfflineLibraries.Write(music, $"Parent Singer/Parent Album/{file}", TaggedAudioAcceptanceTests.Flac([("TITLE", title), ("ALBUM", "Parent Album"), ("ALBUMARTIST", "Parent Singer"), ("ARTIST", "Parent Singer"), ("TRACKNUMBER", number)]));
        }

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Parent Shows", "tvshows", shows);
        await OfflineLibraries.AddAsync(_factory, client, "Parent Music", "music", music);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var views = JsonNode.Parse(await client.GetStringAsync($"/UserViews?userId={user}", token))!["Items"]!.AsArray();
        string View(string name) => views.First(v => v!["Name"]!.ToString() == name)!["Id"]!.GetValue<string>();
        async Task<string> IdAsync(string query, string name)
            => JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&{query}&enableImages=false", token))!["Items"]!.AsArray()
                .First(i => i!["Name"]!.ToString() == name)!["Id"]!.GetValue<string>();

        var parents = new (string Title, string Id)[]
        {
            ("the shows library", View("Parent Shows")),
            ("the show", await IdAsync("includeItemTypes=Series", "Parent Show")),
            ("season 1", await IdAsync("includeItemTypes=Season", "Season 1")),
            ("the music library", View("Parent Music")),
            ("the artist", JsonNode.Parse(await client.GetStringAsync($"/Artists/Parent%20Singer?userId={user}", token))!["Id"]!.GetValue<string>()),
            ("the album", await IdAsync("includeItemTypes=MusicAlbum", "Parent Album")),
        };
        var first = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Episode&sortBy=ParentIndexNumber,IndexNumber&enableImages=false", token))!["Items"]!.AsArray()[0]!;
        var episode = first["Id"]!.GetValue<string>();
        recorder.Note($"the first episode: {first["Name"]}, season {first["ParentIndexNumber"]} episode {first["IndexNumber"]}");
        var firstSong = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Audio&sortBy=SortName&enableImages=false", token))!["Items"]!.AsArray()[0]!;
        var song = firstSong["Id"]!.GetValue<string>();
        recorder.Note($"the first song: {firstSong["Name"]}");

        // The first collection would add the collections library, and the scan that starts could
        // save the collection without its member: add the library, and let its scan end, first.
        await _factory.AddCollectionsLibraryAsync();
        var episodeSet = JsonNode.Parse(await recorder.SendAsync(HttpMethod.Post, $"/Collections?name=Episode%20Set&ids={episode}"))!["Id"]!.GetValue<string>();
        var songSet = JsonNode.Parse(await recorder.SendAsync(HttpMethod.Post, $"/Collections?name=Song%20Set&ids={song}"))!["Id"]!.GetValue<string>();
        await _factory.ScanLibraryAsync();

        // Wait until both collections list their member, for at most thirty seconds.
        string members = string.Empty;
        for (var attempt = 0; attempt < 300; attempt++)
        {
            await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
            members = await NamesAsync(client, $"userId={user}&parentId={episodeSet}") + " / " + await NamesAsync(client, $"userId={user}&parentId={songSet}");
            if (members == $"{first["Name"]} (Episode) / {firstSong["Name"]} (Audio)")
            {
                break;
            }

            await Task.Delay(100, token);
        }

        recorder.Note($"the collections hold: {members}");

        using (var made = await client.PostAsync(new Uri("/Auth/Keys?app=ParentGrouping", UriKind.Relative), null, token))
        {
            recorder.Note($"key made: {(int)made.StatusCode}");
        }

        var key = JsonNode.Parse(await client.GetStringAsync("/Auth/Keys", token))!["Items"]!.AsArray()
            .Single(k => k!["AppName"]!.GetValue<string>() == "ParentGrouping")!["AccessToken"]!.GetValue<string>();
        using var keyed = _factory.CreateClient();
        keyed.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", $"MediaBrowser Token=\"{key}\"");

        foreach (var grouped in new[] { false, true })
        {
            var configuration = JsonNode.Parse(await client.GetStringAsync("/System/Configuration", token))!.AsObject();
            configuration["EnableGroupingMoviesIntoCollections"] = grouped;
            configuration["EnableGroupingShowsIntoCollections"] = grouped;
            using (var content = new StringContent(configuration.ToJsonString(), Encoding.UTF8, "application/json"))
            using (var response = await client.PostAsync(new Uri("/System/Configuration", UriKind.Relative), content, token))
            {
                recorder.Note($"-- movies and shows {(grouped ? string.Empty : "not ")}grouped: {(int)response.StatusCode}");
            }

            foreach (var (title, id) in parents)
            {
                recorder.Note($"below {title}, for the user: [{await NamesAsync(client, $"userId={user}&parentId={id}&recursive=true")}]");
                recorder.Note($"below {title}, for the key: [{await NamesAsync(keyed, $"parentId={id}&recursive=true")}]");
            }

            recorder.Note($"in season 1, for the user: [{await NamesAsync(client, $"userId={user}&parentId={parents[2].Id}")}]");
            recorder.Note($"in the album, for the user: [{await NamesAsync(client, $"userId={user}&parentId={parents[5].Id}")}]");
        }

        recorder.Verify(Suite, "parent-grouping");

        async Task<string> NamesAsync(HttpClient http, string query)
            => string.Join(", ", JsonNode.Parse(await http.GetStringAsync($"/Items?{query}&sortBy=SortName&enableImages=false", token))!["Items"]!.AsArray()
                .Select(i => $"{i!["Name"]} ({i["Type"]})"));
    }

#pragma warning disable CA1034 // Nested types should not be visible: the fixture belongs to this suite alone.
    /// <summary>
    /// The acceptance server of this suite alone, as it changes how the server groups items.
    /// </summary>
    public sealed class ParentGroupingFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034
}
