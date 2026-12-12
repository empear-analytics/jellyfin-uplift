using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// What a scan reads from tvshow.nfo files: ids from the attributes of the id element and from
/// its content, air days and time, statuses known and unknown, named seasons (one that names a
/// season, a blank name, a number that is not a number, a season the show lacks), and a provider
/// URL after the closing tag. For each show its ids, air schedule, status and season names are
/// listed.
/// </summary>
public sealed class SeriesNfoAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "SeriesNfo";

    private readonly AcceptanceApplicationFactory _factory;

    public SeriesNfoAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task SeriesNfo_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "seriesnfo-" + Path.GetFileName(_factory.Root));

        void Show(string name, string nfo, params int[] seasons)
        {
            foreach (var season in seasons)
            {
                OfflineLibraries.Write(root, $"shows/{name}/Season {season}/{name} S{season:00}E01.mkv", "not real media");
            }

            OfflineLibraries.Write(root, $"shows/{name}/tvshow.nfo", nfo);
        }

        Show(
            "Attribute Show",
            """
            <?xml version="1.0" encoding="utf-8"?>
            <tvshow>
              <title>Attribute Show</title>
              <id TMDB="1234" TVDB="5678" IMDB="tt0001111">not an id</id>
              <airs_dayofweek>Daily</airs_dayofweek>
              <airs_time>8:00 PM</airs_time>
              <status>Continuing</status>
              <namedseason number="1">The Pilot Year</namedseason>
              <namedseason number="2">  </namedseason>
              <namedseason number="two">Not A Number</namedseason>
              <namedseason number="9">A Season It Lacks</namedseason>
            </tvshow>
            """,
            1,
            2);
        Show(
            "Content Show",
            """
            <?xml version="1.0" encoding="utf-8"?>
            <tvshow>
              <title>Content Show</title>
              <id>tt0002222</id>
              <airs_dayofweek>Monday</airs_dayofweek>
              <status>Ended</status>
            </tvshow>
            """,
            1);
        Show(
            "Odd Show",
            """
            <?xml version="1.0" encoding="utf-8"?>
            <tvshow>
              <title>Odd Show</title>
              <id>12345</id>
              <airs_dayofweek>Someday</airs_dayofweek>
              <status>Cancelled Twice</status>
            </tvshow>
            """,
            3);
        Show(
            "Url Show",
            """
            <?xml version="1.0" encoding="utf-8"?>
            <tvshow>
              <title>Url Show</title>
              <status> </status>
            </tvshow>
            https://www.themoviedb.org/tv/4242
            """,
            1);
        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Series Nfo", "tvshows", Path.Combine(root, "shows"));
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
        await SeriesNames.SettleAsync(_factory, client, user, root);

        var shows = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Series&fields=Path", token))!["Items"]!.AsArray()
            .Where(s => s!["Path"]!.GetValue<string>().StartsWith(root, StringComparison.Ordinal))
            .OrderBy(s => s!["Name"]!.GetValue<string>(), StringComparer.Ordinal)
            .ToList();
        foreach (var show in shows)
        {
            var item = JsonNode.Parse(await client.GetStringAsync($"/Items/{show!["Id"]}?userId={user}", token))!;
            var ids = (item["ProviderIds"] as JsonObject ?? []).OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key} {p.Value}");
            var days = item["AirDays"] is JsonArray array ? string.Join(" ", array) : "-";
            var seasons = JsonNode.Parse(await client.GetStringAsync($"/Shows/{show["Id"]}/Seasons?userId={user}", token))!["Items"]!.AsArray()
                .Select(s => $"{s!["IndexNumber"]?.ToString() ?? "-"} {s["Name"]}");
            recorder.Note($"{item["Name"]}: ids {string.Join(", ", ids)}; air days {days}; air time {item["AirTime"]?.ToString() ?? "-"}; status {item["Status"]?.ToString() ?? "-"}; seasons {string.Join(", ", seasons)}");
        }

        recorder.Verify(Suite, "flow-series-nfo");
    }
}
