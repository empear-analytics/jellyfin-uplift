using System;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Jellyfin.LiveTv.Guide;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Acceptance tests for HDHomeRun tuners, whose devices are HTTP files of the upstream stub: a
/// model that transcodes (a stream per profile), one that does not and imports favourites
/// only, one without discover.json (an older model) and one whose discover.json is not JSON.
/// The channels each brings, the media sources of a channel, a legacy channel, and removing a
/// tuner.
/// </summary>
/// <remarks>
/// Nothing here discovers devices on the network (UDP) or opens a stream. A class of its own,
/// with live TV setup of its own. Set JELLYFIN_ACCEPTANCE_RECORD=1 to (re)record.
/// </remarks>
public sealed class HdHomerunAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "HdHomerun";

    private const string Device = UpstreamStub.FilesUrl + "hdhr-";

    private readonly AcceptanceApplicationFactory _factory;

    public HdHomerunAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task HdHomerun_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();

        static void Serve(string name, string json) => UpstreamStub.Files["hdhr-" + name] = (Encoding.UTF8.GetBytes(json), "application/json");

        Serve("transcoding/discover.json", $$"""{"FriendlyName":"HDHomeRun EXTEND","ModelNumber":"HDTC-2US","FirmwareName":"hdhomeruntc_atsc","FirmwareVersion":"20200101","DeviceID":"1A2B3C4D","DeviceAuth":"secret","BaseURL":"{{Device}}transcoding","LineupURL":"{{Device}}transcoding/lineup.json","TunerCount":2}""");
        Serve("transcoding/lineup.json", $$"""
            [
              {"GuideNumber":"2.1","GuideName":"Alpha HD","VideoCodec":"H264","AudioCodec":"AC3","HD":true,"Favorite":true,"URL":"{{Device}}transcoding/auto/v2.1"},
              {"GuideNumber":"4.1","GuideName":"Beta","VideoCodec":"MPEG2","AudioCodec":"AC3","URL":"{{Device}}transcoding/auto/v4.1"},
              {"GuideNumber":"5.1","GuideName":"Locked","DRM":true,"URL":"{{Device}}transcoding/auto/v5.1"},
              {"GuideNumber":"7.1","GuideName":"Legacy","VideoCodec":"MPEG2","URL":"hdhomerun://1A2B3C4D-0/ch7"}
            ]
            """);
        Serve("plain/discover.json", $$"""{"FriendlyName":"HDHomeRun FLEX 4K","ModelNumber":"HDFX-4K","DeviceID":"5E6F7A8B","BaseURL":"{{Device}}plain","TunerCount":4}""");
        Serve("plain/lineup.json", $$"""
            [
              {"GuideNumber":"10.1","GuideName":"Favourite One","VideoCodec":"HEVC","AudioCodec":"AAC","HD":true,"Favorite":true,"URL":"{{Device}}plain/auto/v10.1"},
              {"GuideNumber":"11.1","GuideName":"Not A Favourite","VideoCodec":"MPEG2","URL":"{{Device}}plain/auto/v11.1"}
            ]
            """);
        Serve("broken/discover.json", "<html>not json</html>");

        async Task<string?> AddAsync(string name, string path, bool favouritesOnly, bool transcoding)
        {
            var json = $$"""{"Type":"hdhomerun","Url":"{{Device}}{{path}}","FriendlyName":"{{name}}","ImportFavoritesOnly":{{favouritesOnly.ToString().ToLowerInvariant()}},"AllowHWTranscoding":{{transcoding.ToString().ToLowerInvariant()}},"TunerCount":0}""";
            using var response = await client.PostAsync(new Uri("/LiveTv/TunerHosts", UriKind.Relative), new StringContent(json, Encoding.UTF8, "application/json"), token);
            var body = await response.Content.ReadAsStringAsync(token);
            if (!response.IsSuccessStatusCode)
            {
                recorder.Note($"add {name}: {(int)response.StatusCode} {response.StatusCode}");
                return null;
            }

            var tuner = JsonNode.Parse(body)!;
            recorder.Note($"add {name}: {(int)response.StatusCode}, device id {tuner["DeviceId"]?.ToString() ?? "-"}, type {tuner["Type"]}");
            return tuner["Id"]!.GetValue<string>();
        }

        await AddAsync("Transcoding tuner", "transcoding", favouritesOnly: false, transcoding: true);
        await AddAsync("Plain tuner", "plain", favouritesOnly: true, transcoding: true);
        var older = await AddAsync("Older tuner", "older", favouritesOnly: false, transcoding: false);
        await AddAsync("Broken tuner", "broken", favouritesOnly: false, transcoding: false);
        await recorder.SendAsync(HttpMethod.Get, "/LiveTv/TunerHosts/Types");

        await _factory.RunTaskAsync<RefreshGuideScheduledTask>();
        var channels = JsonNode.Parse(await client.GetStringAsync($"/LiveTv/Channels?userId={user}&sortBy=SortName", token))!["Items"]!.AsArray();
        recorder.Note("channels: " + string.Join(", ", channels.Select(c => $"{c!["Number"]} {c["Name"]}").Order(StringComparer.Ordinal)));

        foreach (var channel in channels.OrderBy(c => c!["Number"]!.GetValue<string>(), StringComparer.Ordinal))
        {
            var playback = JsonNode.Parse(await (await client.PostAsync(new Uri($"/Items/{channel!["Id"]}/PlaybackInfo?userId={user}", UriKind.Relative), new StringContent("{}", Encoding.UTF8, "application/json"), token)).Content.ReadAsStringAsync(token))!;
            recorder.Note($"-- sources of {channel["Number"]} {channel["Name"]}");
            foreach (var source in playback["MediaSources"]?.AsArray() ?? [])
            {
                var streams = source!["MediaStreams"]!.AsArray();
                var video = streams.FirstOrDefault(s => s!["Type"]!.GetValue<string>() == "Video");
                var audio = streams.FirstOrDefault(s => s!["Type"]!.GetValue<string>() == "Audio");
                recorder.Note($"{source["Id"]!.GetValue<string>().Split('_')[0]}: {source["Protocol"]} {source["Container"]}, opening {source["RequiresOpening"]}, video {video?["Codec"]?.ToString() ?? "-"} {video?["Width"]?.ToString() ?? "-"}x{video?["Height"]?.ToString() ?? "-"} at {video?["BitRate"]?.ToString() ?? "-"}, interlaced {video?["IsInterlaced"]?.ToString() ?? "-"}, audio {audio?["Codec"]?.ToString() ?? "-"} at {audio?["BitRate"]?.ToString() ?? "-"}, bitrate {source["Bitrate"]?.ToString() ?? "-"}");
            }
        }

        // The device files the server asked for.
        recorder.Note("device requests: " + string.Join(", ", _factory.Upstream.Requests.Where(r => r.StartsWith("GET files/hdhr-", StringComparison.Ordinal)).Select(r => r["GET files/hdhr-".Length..]).Distinct().Order(StringComparer.Ordinal)));

        // Removing the older tuner, and the channels after another refresh.
        if (older is not null)
        {
            using var response = await client.DeleteAsync(new Uri($"/LiveTv/TunerHosts?id={older}", UriKind.Relative), token);
            recorder.Note($"remove the older tuner: {(int)response.StatusCode} {response.StatusCode}");
        }

        var configuration = JsonNode.Parse(await client.GetStringAsync("/System/Configuration/livetv", token))!;
        recorder.Note("tuners configured: " + string.Join(", ", configuration["TunerHosts"]!.AsArray().Select(t => $"{t!["FriendlyName"]} ({t["Type"]}, favourites only {t["ImportFavoritesOnly"]}, transcoding {t["AllowHWTranscoding"]})").Order(StringComparer.Ordinal)));

        recorder.Verify(Suite, "flow-hdhomerun");
    }
}
