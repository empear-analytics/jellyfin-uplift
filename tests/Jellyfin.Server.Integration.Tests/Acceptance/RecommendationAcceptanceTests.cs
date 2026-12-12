using System;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Acceptance tests for movie recommendations and similar items once a user has played and
/// liked movies that share directors, actors and genres.
/// </summary>
/// <remarks>
/// A class of its own, because it edits the library's movies and the user's play state. The
/// server picks baselines at random, so each category is noted with its items sorted, and the
/// categories are sorted too. Set JELLYFIN_ACCEPTANCE_RECORD=1 to (re)record.
/// </remarks>
[TestCaseOrderer(typeof(OrdinalTestCaseOrderer))]
public sealed class RecommendationAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "Recommendations";

    private readonly AcceptanceApplicationFactory _factory;

    public RecommendationAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Recommendations_MatchRecording()
    {
        var library = await AcceptanceLibrary.GetAsync(_factory);
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var user = library.UserId.ToString("N");
        var movies = library.Movies.Select(m => m.Id.ToString("N")).ToArray();
        var token = TestContext.Current.CancellationToken;

        async Task EditAsync(string id, params (string Name, string Type)[] people)
        {
            var dto = JsonNode.Parse(await client.GetStringAsync($"/Items/{id}?userId={user}&fields=Overview,Genres,Tags,Studios,People,ProviderIds", token))!.AsObject();
            dto["People"] = new JsonArray([.. people.Select(p => new JsonObject { ["Name"] = p.Name, ["Type"] = p.Type })]);
            using var response = await client.PostAsync(new Uri($"/Items/{id}", UriKind.Relative), new StringContent(dto.ToJsonString(), System.Text.Encoding.UTF8, "application/json"), token);
            recorder.Note($"edit {dto["Name"]}: {(int)response.StatusCode}");
        }

        async Task NoteRecommendationsAsync(string query)
        {
            var categories = JsonNode.Parse(await client.GetStringAsync($"/Movies/Recommendations?userId={user}{query}", token))!.AsArray();
            var lines = categories.Select(c => $"  {c!["RecommendationType"]} ({c["BaselineItemName"]}): " + string.Join(", ", c["Items"]!.AsArray().Select(i => i!["Name"]!.GetValue<string>()).Order(StringComparer.Ordinal)));
            recorder.Note($"/Movies/Recommendations{query} -> {categories.Count}");
            foreach (var line in lines.Order(StringComparer.Ordinal))
            {
                recorder.Note(line);
            }
        }

        async Task NoteSimilarAsync(string url)
        {
            var result = JsonNode.Parse(await client.GetStringAsync(url, token))!;
            var names = result["Items"]!.AsArray().Select(i => i!["Name"]!.GetValue<string>()).Order(StringComparer.Ordinal);
            recorder.Note($"{url.Replace(user, "<user>", StringComparison.Ordinal)} -> {result["TotalRecordCount"]}: {string.Join(", ", names)}");
        }

        await NoteRecommendationsAsync("&categoryLimit=20&itemLimit=10");

        await EditAsync(movies[0], ("Dee Rector", "Director"), ("Ann Actor", "Actor"));
        await EditAsync(movies[1], ("Dee Rector", "Director"), ("Bo Actor", "Actor"));
        await EditAsync(movies[2], ("Ann Actor", "Actor"), ("Guest Star", "GuestStar"));
        await EditAsync(movies[3], ("Other Rector", "Director"), ("Guest Star", "GuestStar"));
        await EditAsync(movies[4], ("Bo Actor", "Writer"));

        // Movie 1 played, movie 4 a favourite, movie 5 liked.
        await client.PostAsync(new Uri($"/UserPlayedItems/{movies[0]}?userId={user}", UriKind.Relative), null, token);
        await client.PostAsync(new Uri($"/UserFavoriteItems/{movies[3]}?userId={user}", UriKind.Relative), null, token);
        await client.PostAsync(new Uri($"/UserItems/{movies[4]}/Rating?userId={user}&likes=true", UriKind.Relative), null, token);

        recorder.Note("-- one played, one favourite, one liked");
        await NoteRecommendationsAsync("&categoryLimit=20&itemLimit=10");
        await NoteRecommendationsAsync("&categoryLimit=20&itemLimit=1");
        await NoteRecommendationsAsync("&categoryLimit=0&itemLimit=10");
        await NoteRecommendationsAsync($"&categoryLimit=20&itemLimit=10&parentId={Guid.NewGuid():N}");

        foreach (var movie in movies)
        {
            await NoteSimilarAsync($"/Movies/{movie}/Similar?userId={user}&limit=10");
        }

        await NoteSimilarAsync($"/Items/{movies[0]}/Similar?userId={user}&limit=10&excludeArtistIds={Guid.NewGuid():N}");
        await NoteSimilarAsync($"/Items/{movies[0]}/Similar?userId={user}&limit=1");
        await NoteSimilarAsync($"/Items/{library.Series.Id:N}/Similar?userId={user}&limit=10");
        await NoteSimilarAsync($"/Items/{library.Album.Id:N}/Similar?userId={user}&limit=10");
        await NoteSimilarAsync($"/Items/{library.Tracks[0].Id:N}/Similar?userId={user}&limit=10");
        await NoteSimilarAsync($"/Items/{library.Artist.Id:N}/Similar?userId={user}&limit=10");

        recorder.Note("-- every movie played");
        foreach (var movie in movies.Skip(1))
        {
            await client.PostAsync(new Uri($"/UserPlayedItems/{movie}?userId={user}", UriKind.Relative), null, token);
        }

        await NoteRecommendationsAsync("&categoryLimit=20&itemLimit=10");

        recorder.Verify(Suite, "flow-recommendations");
    }
}
