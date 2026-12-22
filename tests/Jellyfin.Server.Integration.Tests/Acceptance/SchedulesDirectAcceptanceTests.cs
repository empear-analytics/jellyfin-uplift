using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Jellyfin.LiveTv.Guide;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Acceptance tests for the Schedules Direct guide, whose API the upstream stub answers: login,
/// the account's lineups, adding a lineup the account lacks, headends, countries, the channel
/// mapping options, and a guide refresh with series episodes, a movie, sports, a generic show,
/// a station with no programmes and a programme without details.
/// </summary>
/// <remarks>
/// The tuner is an M3U playlist whose channel numbers match the lineup's. Programmes start at
/// midnight UTC tomorrow, so all are in the guide window and none is airing; dates are masked.
/// A class of its own, with live TV setup of its own. Set JELLYFIN_ACCEPTANCE_RECORD=1 to (re)record.
/// </remarks>
public sealed class SchedulesDirectAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "SchedulesDirect";

    private readonly AcceptanceApplicationFactory _factory;

    public SchedulesDirectAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task SchedulesDirect_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var tomorrow = DateTime.UtcNow.Date.AddDays(1);
        ServeApi(tomorrow);

        var folder = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "sd-" + Path.GetFileName(_factory.Root));
        Directory.CreateDirectory(folder);
        var m3u = Path.Combine(folder, "channels.m3u");
        await File.WriteAllTextAsync(
            m3u,
            "#EXTM3U\n"
            + "#EXTINF:-1 tvg-chno=\"5\",Tuner Five\nhttp://upstream.acceptance.test/live/five.ts\n"
            + "#EXTINF:-1 tvg-chno=\"7\",Tuner Seven\nhttp://upstream.acceptance.test/live/seven.ts\n"
            + "#EXTINF:-1 tvg-chno=\"9.1\",Tuner Nine\nhttp://upstream.acceptance.test/live/nine.ts\n"
            + "#EXTINF:-1 tvg-chno=\"11\",Tuner Eleven\nhttp://upstream.acceptance.test/live/eleven.ts\n",
            token);

        async Task<string?> PostAsync(string title, string url, string json)
        {
            using var response = await client.PostAsync(new Uri(url, UriKind.Relative), new StringContent(json, Encoding.UTF8, "application/json"), token);
            recorder.Note($"{title}: {(int)response.StatusCode} {response.StatusCode}");
            return response.IsSuccessStatusCode ? await response.Content.ReadAsStringAsync(token) : null;
        }

        await PostAsync("add the tuner", "/LiveTv/TunerHosts", LiveTvGuide.TunerHostJson(m3u, "SD tuner"));
        const string Provider = """{"Type":"SchedulesDirect","Username":"acceptance","Password":"secret","ListingsId":"USA-ACC-X","Country":"USA","ZipCode":"12345","EnableAllTuners":true}""";
        var provider = await PostAsync("add the provider", "/LiveTv/ListingProviders?validateLogin=true&validateListings=true", Provider);
        var providerId = provider is null ? string.Empty : JsonNode.Parse(provider)!["Id"]!.GetValue<string>();
        var other = await PostAsync("add a provider whose lineup the account lacks", "/LiveTv/ListingProviders?validateLogin=true&validateListings=true", Provider.Replace("USA-ACC-X", "USA-NEW-Z", StringComparison.Ordinal));
        if (other is not null)
        {
            using var response = await client.DeleteAsync(new Uri($"/LiveTv/ListingProviders?id={JsonNode.Parse(other)!["Id"]}", UriKind.Relative), token);
            recorder.Note($"remove it: {(int)response.StatusCode} {response.StatusCode}");
        }

        await recorder.SendAsync(HttpMethod.Get, "/LiveTv/ListingProviders/Lineups?type=SchedulesDirect&location=12345&country=USA");
        await recorder.SendAsync(HttpMethod.Get, $"/LiveTv/ListingProviders/Lineups?id={providerId}&type=SchedulesDirect&location=12345&country=USA");
        await recorder.SendAsync(HttpMethod.Get, "/LiveTv/ListingProviders/SchedulesDirect/Countries");
        await recorder.SendAsync(HttpMethod.Get, "/LiveTv/ListingProviders/SchedulesDirect/Countries");
        var mapping = JsonNode.Parse(await client.GetStringAsync($"/LiveTv/ChannelMappingOptions?providerId={providerId}", token))!;
        recorder.Note("provider channels: " + string.Join(", ", mapping["ProviderChannels"]!.AsArray().Select(c => $"{c!["Id"]}={c["Name"]}")));
        recorder.Note("mappings: " + string.Join(", ", mapping["Mappings"]!.AsArray().Select(c => $"{c!["Name"]}->{c["Value"]}")));
        recorder.Note("tuner channels: " + string.Join(", ", mapping["TunerChannels"]!.AsArray().Select(c => $"{c!["Name"]}->{c["ProviderChannelName"]?.ToString() ?? "-"}")));

        await _factory.RunTaskAsync<RefreshGuideScheduledTask>();
        var channels = JsonNode.Parse(await client.GetStringAsync($"/LiveTv/Channels?userId={user}", token))!["Items"]!.AsArray();
        recorder.Note("channels: " + string.Join(", ", channels.Select(c => $"{c!["Number"]} {c["Name"]}").Order(StringComparer.Ordinal)));
        var programs = JsonNode.Parse(await client.GetStringAsync($"/LiveTv/Programs?userId={user}&sortBy=StartDate,SortName&fields=Overview,Genres,People,ProviderIds,ChannelInfo", token))!["Items"]!.AsArray();
        // Programmes of the same name and start tie in the server's order, so the notes are sorted.
        var notes = new System.Collections.Generic.List<string>();
        foreach (var program in programs)
        {
            var genres = string.Join("+", program!["Genres"]?.AsArray().Select(g => g!.GetValue<string>()) ?? []);
            var kinds = new[] { "IsSeries", "IsMovie", "IsSports", "IsNews", "IsKids", "IsPremiere", "IsLive", "IsRepeat" }.Where(k => program[k]?.GetValue<bool>() == true);
            notes.Add($"{program["ChannelName"]?.ToString() ?? program["ChannelId"]?.ToString()}: {program["Name"]} | episode {program["EpisodeTitle"]?.ToString() ?? "-"} S{program["ParentIndexNumber"]?.ToString() ?? "-"}E{program["IndexNumber"]?.ToString() ?? "-"} | year {program["ProductionYear"]?.ToString() ?? "-"} | rating {program["OfficialRating"]?.ToString() ?? "-"} | genres {genres} | {string.Join("+", kinds)} | hd {program["IsHD"]?.ToString() ?? "-"} | overview {program["Overview"]?.ToString() ?? "-"} | images {string.Join("+", (program["ImageTags"] as JsonObject ?? []).Select(i => i.Key).Order(StringComparer.Ordinal))}");
        }

        foreach (var note in notes.Order(StringComparer.Ordinal))
        {
            recorder.Note(note);
        }

        // The API calls the server made (not the image downloads, which may come later).
        recorder.Note("api calls: " + string.Join(", ", _factory.Upstream.Requests.Where(r => r.Contains(" sd/", StringComparison.Ordinal) && !r.Contains("sd/image/", StringComparison.Ordinal)).Distinct().Order(StringComparer.Ordinal)));

        recorder.Verify(Suite, "flow-schedules-direct");
    }

    private static void ServeApi(DateTime tomorrow)
    {
        static (byte[] Body, string ContentType) Json(string json) => (Encoding.UTF8.GetBytes(json), "application/json");
        string At(double hours) => tomorrow.AddHours(hours).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

        UpstreamStub.Files["sd/token"] = Json("""{"code":0,"message":"OK","serverID":"acceptance","datetime":"2020-01-01T00:00:00Z","token":"acceptance-token"}""");
        UpstreamStub.Files["sd/lineups"] = Json("""{"code":0,"serverID":"acceptance","lineups":[{"lineup":"USA-ACC-X","name":"Acceptance Cable","transport":"Cable","location":"Testville","uri":"/20141201/lineups/USA-ACC-X"}]}""");
        UpstreamStub.Files["sd/lineups/USA-ACC-X"] = Json("""
            {"map":[{"stationID":"1001","channel":"005"},{"stationID":"1002","logicalChannelNumber":"7"},{"stationID":"1003","atscMajor":9,"atscMinor":1},{"stationID":"1004","channel":"11"}],
             "stations":[{"stationID":"1001","name":"SD One","callsign":"SDONE","affiliate":"ABC","logo":{"URL":"https://logos.invalid/one.png","height":100,"width":100}},{"stationID":"1002","name":"SD Seven","callsign":"SDSEV"},{"stationID":"1003","callsign":"SDNINE"}],
             "metadata":{"lineup":"USA-ACC-X","modified":"2020-01-01T00:00:00Z","transport":"Cable"}}
            """);
        UpstreamStub.Files["sd/headends"] = Json("""[{"headend":"H1","transport":"Cable","location":"Testville","lineups":[{"lineup":"USA-ACC-X","name":"Acceptance Cable","uri":"/20141201/lineups/USA-ACC-X"},{"name":"","uri":"/20141201/lineups/USA-OTHER-Y"}]}]""");
        UpstreamStub.Files["sd/available/countries"] = Json("""{"North America":[{"fullName":"United States","shortName":"USA","postalCodeExample":"12345"}]}""");

        UpstreamStub.Responders["sd/schedules"] = body =>
        {
            var station = JsonNode.Parse(body)![0]!["stationID"]!.GetValue<string>();
            var programs = station switch
            {
                "1001" => $$"""[{"programID":"EP0000010002","airDateTime":"{{At(0)}}","duration":3600,"md5":"a1","new":true,"audioProperties":["dd 5.1"],"videoProperties":["hdtv"]},{"programID":"MV0000020000","airDateTime":"{{At(1)}}","duration":7200,"md5":"a2","audioProperties":["atmos"],"videoProperties":["sdtv"]}]""",
                "1002" => $$"""[{"programID":"EP0000010003","airDateTime":"{{At(0)}}","duration":3600,"md5":"b1","premiere":true,"audioProperties":["stereo"]},{"programID":"SP0000030001","airDateTime":"{{At(1)}}","duration":5400,"md5":"b2","liveTapeDelay":"Live","audioProperties":["mono"]},{"programID":"SH0000040000","airDateTime":"{{At(2.5)}}","duration":1800,"md5":"b3","isPremiereOrFinale":"Series Premiere"}]""",
                "1004" => $$"""[{"programID":"EP9999990001","airDateTime":"{{At(0)}}","duration":1800,"md5":"d1"}]""",
                _ => "[]"
            };
            return Json($$"""[{"stationID":"{{station}}","programs":{{programs}}}]""");
        };
        UpstreamStub.Files["sd/programs"] = Json("""
            [
              {"programID":"EP0000010002","titles":[{"title120":"Acceptance Drama"}],"episodeTitle150":"The Second One","descriptions":{"description1000":[{"descriptionLanguage":"en","description":"A long description of the second episode."}],"description100":[{"descriptionLanguage":"en","description":"Short."}]},"originalAirDate":"2019-05-04","genres":["Drama",""],"metadata":[{"Gracenote":{"season":2,"episode":3}}],"contentRating":[{"body":"USA Parental Rating","code":"TV14"}],"entityType":"Episode","showType":"Series","hasImageArtwork":true},
              {"programID":"EP0000010003","titles":[{"title120":"Acceptance Drama"}],"episodeTitle150":"The Third One","descriptions":{"description100":[{"descriptionLanguage":"en","description":"Only a short description."}]},"genres":["Drama","Children"],"metadata":[{"Gracenote":{"season":2,"episode":0}}],"contentRating":[{"body":"MPAA","code":"Not Rated"}],"entityType":"Episode","hasImageArtwork":true},
              {"programID":"MV0000020000","titles":[{"title120":"Acceptance Movie"}],"genres":["Action"],"movie":{"year":"1998","duration":7200},"contentRating":[{"body":"MPAA","code":"PG-13"}],"entityType":"Movie","hasImageArtwork":true,"audience":"Adults"},
              {"programID":"SP0000030001","titles":[{"title120":"Acceptance Game"}],"genres":["Sports event","News"],"entityType":"Sports"},
              {"programID":"SH0000040000","titles":[{"title120":"Generic Show"}],"entityType":"Show","audience":"Children"}
            ]
            """);
        UpstreamStub.Files["sd/metadata/programs/"] = Json("""
            [
              {"programID":"EP00000100","data":[{"width":"240","height":"360","uri":"assets/drama-poster.jpg","size":"Md","aspect":"2x3","category":"Banner-L1","text":"yes","primary":"true","tier":"Series"},{"width":"1280","height":"720","uri":"assets/drama-wide.jpg","size":"Lg","aspect":"16x9","category":"Iconic","text":"no","tier":"Series"},{"width":"960","height":"540","uri":"https://images.invalid/drama-thumb.jpg","size":"Md","aspect":"16x9","category":"Iconic","text":"yes"}]},
              {"programID":"MV00000200","code":5000,"message":"no images"}
            ]
            """);
    }
}
