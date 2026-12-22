using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using MediaBrowser.Controller.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// What the server makes of the ratings written in metadata: "Rated R", a country before the
/// rating ("US:PG-13", "Germany: FSK-18", "DE-FSK-16"), lists of ratings ("SE:15 / SE:15+"),
/// plain ages, unrated markers and ratings no system knows; seen as the age at which a user who
/// may not see unrated movies first sees each one. And the ratings offered for the server's
/// country, for a country with a rating system, one without, and one no one knows.
/// </summary>
public sealed class RatingScoreAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "RatingScores";

    private static readonly string[] _ratings =
    [
        "PG-13", "Rated R", "Rated: PG", "US:PG-13", "Germany: FSK-18", "DE-FSK-16", "de:12", "FSK-6", "SE:15 / SE:15+", "XX:Foo / DE:12",
        "Foo / Bar", "NR", "IT-NR", "n/a", "15", "M/12", "Sweden: 11", "DE:99", "DE:Nonsense", "TV-MA", "GB-12A", "UK:15", "AU: MA15+",
    ];

    private static readonly int[] _ages = [0, 6, 7, 10, 11, 12, 13, 14, 15, 16, 17, 18, 21, 99, 1000];

    private readonly AcceptanceApplicationFactory _factory;

    public RatingScoreAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task RatingScores_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        OfflineLibraries.DisableRemoteFetchers(_factory);

        var configuration = _factory.Services.GetRequiredService<IServerConfigurationManager>().Configuration;
        var country = configuration.MetadataCountryCode;
        try
        {
            foreach (var code in new[] { "US", "DE", "SE", "XX" })
            {
                configuration.MetadataCountryCode = code;
                var ratings = JsonNode.Parse(await client.GetStringAsync("/Localization/ParentalRatings", token))!.AsArray();
                recorder.Note($"ratings offered for {code}: {string.Join(", ", ratings.Select(r => $"{r!["Name"]}={r["Value"]?.ToString() ?? "-"}"))}");
            }
        }
        finally
        {
            configuration.MetadataCountryCode = country;
        }

        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "ratings-" + Path.GetFileName(_factory.Root));
        for (var i = 0; i < _ratings.Length; i++)
        {
            var name = $"Rating {i:00}";
            OfflineLibraries.Write(root, $"{name} (2001)/{name} (2001).mkv");
            OfflineLibraries.Write(root, $"{name} (2001)/{name} (2001).nfo", $"<movie><title>{name}</title><year>2001</year><mpaa>{System.Security.SecurityElement.Escape(_ratings[i])}</mpaa></movie>");
        }

        await OfflineLibraries.AddAsync(_factory, client, "Rated Movies", "movies", root);
        await _factory.ScanLibraryAsync();

        string viewer;
        using (var response = await client.PostAsync(new Uri("/Users/New", UriKind.Relative), new StringContent("""{"Name":"Rating Viewer","Password":"viewer-secret"}""", Encoding.UTF8, "application/json"), token))
        {
            viewer = JsonNode.Parse(await response.Content.ReadAsStringAsync(token))!["Id"]!.GetValue<string>();
        }

        var firstSeen = new Dictionary<string, int>();
        foreach (var age in _ages)
        {
            var policy = JsonNode.Parse(await client.GetStringAsync($"/Users/{viewer}", token))!["Policy"]!.AsObject();
            policy["MaxParentalRating"] = age;
            policy["BlockUnratedItems"] = new JsonArray("Movie");
            using (await client.PostAsync(new Uri($"/Users/{viewer}/Policy", UriKind.Relative), new StringContent(policy.ToJsonString(), Encoding.UTF8, "application/json"), token))
            {
            }

            var seen = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={viewer}&recursive=true&includeItemTypes=Movie", token))!["Items"]!.AsArray();
            foreach (var movie in seen)
            {
                firstSeen.TryAdd(movie!["Name"]!.GetValue<string>(), age);
            }
        }

        var all = JsonNode.Parse(await client.GetStringAsync("/Items?recursive=true&includeItemTypes=Movie&sortBy=SortName&fields=OfficialRating", token))!["Items"]!.AsArray();
        foreach (var movie in all)
        {
            var name = movie!["Name"]!.GetValue<string>();
            recorder.Note($"{movie["OfficialRating"]?.ToString() ?? "(none)"}: {(firstSeen.TryGetValue(name, out var age) ? "seen from " + age : "never seen (unrated)")}");
        }

        recorder.Note("-- filtering by rating");
        foreach (var query in new[] { "maxOfficialRating=PG-13", "minOfficialRating=R", "minOfficialRating=PG&maxOfficialRating=DE-FSK-16", "maxOfficialRating=PG-13&hasParentalRating=true", "minOfficialRating=PG&hasParentalRating=true" })
        {
            var items = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={viewer}&recursive=true&includeItemTypes=Movie&sortBy=SortName&fields=OfficialRating&{query}", token))!["Items"]!.AsArray();
            recorder.Note($"{query}, for the viewer allowed everything rated: {string.Join(", ", items.Select(i => i!["OfficialRating"]?.ToString() ?? "(none)"))}");
        }

        recorder.Verify(Suite, "flow-rating-scores");
    }
}
