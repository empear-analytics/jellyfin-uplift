using System;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// The external links of items: a movie, an episode and a person with an IMDb id, a show with one
/// and its season, a season whose show has none, and a movie without ids. Recorded: the links of
/// each item, and the updates that set the ids.
/// </summary>
public sealed class ExternalUrlsAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "ExternalUrls";

    private readonly AcceptanceApplicationFactory _factory;

    public ExternalUrlsAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ExternalUrls_MatchRecording()
    {
        var library = await AcceptanceLibrary.GetAsync(_factory);
        using var admin = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, admin);
        var token = TestContext.Current.CancellationToken;
        var user = library.UserId.ToString("N");
        var movie = library.Movies[0].Id.ToString("N");
        var plain = library.Movies[1].Id.ToString("N");
        var series = library.Series.Id.ToString("N");
        var episode = library.Episodes[0].Id.ToString("N");

        async Task<JsonObject> GetAsync(string id) => JsonNode.Parse(await admin.GetStringAsync($"/Items/{id}?userId={user}", token))!.AsObject();

        async Task SetAsync(string id, Action<JsonObject> change)
        {
            var item = await GetAsync(id);
            change(item);
            await recorder.SendAsync(HttpMethod.Post, $"/Items/{id}", item.ToJsonString());
        }

        async Task ShowAsync(string what, string id)
        {
            var urls = JsonNode.Parse(await admin.GetStringAsync($"/Items?userId={user}&ids={id}&fields=ExternalUrls,ProviderIds&enableImages=false&enableUserData=false", token))!["Items"]!.AsArray().Single()!["ExternalUrls"]?.AsArray() ?? [];
            recorder.Note($"{what}: {urls.Count} links");
            foreach (var url in urls.Select(u => $"{u!["Name"]} {u["Url"]}").Order(StringComparer.Ordinal))
            {
                recorder.Note("  " + url);
            }
        }

        recorder.Note("-- the season before its show has an id");
        var season = library.Episodes[0].SeasonId.ToString("N");
        await ShowAsync("season", season);

        recorder.Note("-- the ids");
        await SetAsync(movie, i => i["ProviderIds"] = new JsonObject { ["Imdb"] = "tt0000101" });
        await SetAsync(series, i => i["ProviderIds"] = new JsonObject { ["Imdb"] = "tt0000202" });
        await SetAsync(episode, i => i["ProviderIds"] = new JsonObject { ["Imdb"] = "tt0000303" });
        await SetAsync(plain, i =>
        {
            i["ProviderIds"] = new JsonObject();
            i["People"] = new JsonArray(new JsonObject { ["Name"] = "Edge Linked Actor", ["Type"] = "Actor", ["Role"] = "Lead" });
        });
        var person = JsonNode.Parse(await admin.GetStringAsync($"/Persons?userId={user}&searchTerm=Edge%20Linked%20Actor", token))!["Items"]!.AsArray()
            .First(p => p!["Name"]!.GetValue<string>() == "Edge Linked Actor")!["Id"]!.GetValue<string>();
        await SetAsync(person, i => i["ProviderIds"] = new JsonObject { ["Imdb"] = "nm0000404" });

        recorder.Note("-- the links");
        await ShowAsync("movie", movie);
        await ShowAsync("movie without ids", plain);
        await ShowAsync("show", series);
        await ShowAsync("season of the show", season);
        await ShowAsync("episode", episode);
        await ShowAsync("person", person);

        recorder.Note("-- the ids taken away again");
        await SetAsync(movie, i => i["ProviderIds"] = new JsonObject());
        await SetAsync(series, i => i["ProviderIds"] = new JsonObject());
        await SetAsync(episode, i => i["ProviderIds"] = new JsonObject());
        await SetAsync(plain, i => i["People"] = new JsonArray());
        await ShowAsync("movie", movie);
        await ShowAsync("season of the show", season);

        recorder.Verify(Suite, "flow-external-urls");
    }
}
