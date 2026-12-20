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
/// Streams opened from HDHomeRun tuners whose devices are files of the upstream stub: a model that
/// transcodes, added without the http:// of its address and limited to one tuner, opened under
/// each of its profiles, and then twice at once; a model that does not transcode; and a tuner
/// added without an address. For each stream the device file the server fetched is listed.
/// </summary>
public sealed class HdHomerunStreamAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "HdHomerunStreams";

    private const string Device = UpstreamStub.FilesUrl + "hdhrs-";

    private static readonly string[] _profiles = [string.Empty, "?transcode=mobile", "?transcode=heavy", "?transcode=internet720", "?transcode=internet540", "?transcode=internet480", "?transcode=internet360", "?transcode=internet240"];

    private readonly AcceptanceApplicationFactory _factory;

    public HdHomerunStreamAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task HdHomerunStreams_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();

        static void Serve(string name, string body, string type = "application/json") => UpstreamStub.Files["hdhrs-" + name] = (Encoding.UTF8.GetBytes(body), type);

        Serve("tc/discover.json", $$"""{"FriendlyName":"HDHomeRun EXTEND","ModelNumber":"HDTC-2US","DeviceID":"9A8B7C6D","BaseURL":"{{Device}}tc","LineupURL":"{{Device}}tc/lineup.json","TunerCount":2}""");
        Serve("tc/lineup.json", $$"""
            [
              {"GuideNumber":"21.1","GuideName":"Stream One","VideoCodec":"H264","AudioCodec":"AC3","HD":true,"URL":"{{Device}}tc/auto/v21.1"},
              {"GuideNumber":"22.1","GuideName":"Stream Two","VideoCodec":"MPEG2","AudioCodec":"AC3","URL":"{{Device}}tc/auto/v22.1"}
            ]
            """);
        Serve("plain/discover.json", $$"""{"FriendlyName":"HDHomeRun FLEX","ModelNumber":"HDFX-2US","DeviceID":"1F2E3D4C","BaseURL":"{{Device}}plain","TunerCount":2}""");
        Serve("plain/lineup.json", $$"""[{"GuideNumber":"31.1","GuideName":"Plain Stream","VideoCodec":"MPEG2","AudioCodec":"AC3","URL":"{{Device}}plain/auto/v31.1"}]""");
        foreach (var channel in new[] { "tc/auto/v21.1", "tc/auto/v22.1", "plain/auto/v31.1" })
        {
            foreach (var profile in _profiles)
            {
                Serve(channel + profile, "not really a transport stream " + channel + profile, "video/mp2t");
            }
        }

        async Task<string?> AddAsync(string title, string url, int tunerCount)
        {
            var json = new JsonObject { ["Type"] = "hdhomerun", ["Url"] = url, ["FriendlyName"] = title, ["ImportFavoritesOnly"] = false, ["AllowHWTranscoding"] = true, ["TunerCount"] = tunerCount };
            using var response = await client.PostAsync(new Uri("/LiveTv/TunerHosts", UriKind.Relative), new StringContent(json.ToJsonString(), Encoding.UTF8, "application/json"), token);
            var body = await response.Content.ReadAsStringAsync(token);
            if (!response.IsSuccessStatusCode)
            {
                recorder.Note($"add {title}: {(int)response.StatusCode}");
                return null;
            }

            var tuner = JsonNode.Parse(body)!;
            recorder.Note($"add {title}: {(int)response.StatusCode}, url {tuner["Url"]?.ToString().Replace(UpstreamStub.FilesUrl, "<files>/", StringComparison.Ordinal)}, device id {tuner["DeviceId"]?.ToString() ?? "-"}");
            return tuner["Id"]!.GetValue<string>();
        }

        await AddAsync("Transcoding tuner without http://", (Device + "tc")["http://".Length..], tunerCount: 1);
        await AddAsync("Plain tuner", Device + "plain", tunerCount: 0);
        await AddAsync("Tuner without an address", string.Empty, tunerCount: 0);
        await _factory.RunTaskAsync<RefreshGuideScheduledTask>();
        var channels = JsonNode.Parse(await client.GetStringAsync($"/LiveTv/Channels?userId={user}&sortBy=SortName", token))!["Items"]!.AsArray();
        recorder.Note("channels: " + string.Join(", ", channels.Select(c => $"{c!["Number"]} {c["Name"]}").Order(StringComparer.Ordinal)));
        string Channel(string number) => channels.First(c => c!["Number"]!.GetValue<string>() == number)!["Id"]!.GetValue<string>();

        async Task<JsonArray> SourcesAsync(string channel)
        {
            using var response = await client.PostAsync(new Uri($"/Items/{channel}/PlaybackInfo?userId={user}", UriKind.Relative), new StringContent("{}", Encoding.UTF8, "application/json"), token);
            return JsonNode.Parse(await response.Content.ReadAsStringAsync(token))!["MediaSources"]!.AsArray();
        }

        async Task<string?> OpenAsync(string title, string channel, JsonNode source)
        {
            _factory.Upstream.Requests.Clear();
            var openToken = Uri.EscapeDataString(source["OpenToken"]!.GetValue<string>());
            using var response = await client.PostAsync(new Uri($"/LiveStreams/Open?openToken={openToken}&userId={user}&itemId={channel}", UriKind.Relative), new StringContent("{}", Encoding.UTF8, "application/json"), token);
            var body = await response.Content.ReadAsStringAsync(token);
            var fetched = string.Join(", ", _factory.Upstream.Requests.Where(r => r.Contains("/auto/", StringComparison.Ordinal)).Select(r => r.Replace("GET files/hdhrs-", string.Empty, StringComparison.Ordinal)).Distinct());
            if (!response.IsSuccessStatusCode)
            {
                recorder.Note($"{title}: {(int)response.StatusCode}{(fetched.Length == 0 ? string.Empty : ", fetched " + fetched)}");
                return null;
            }

            var opened = JsonNode.Parse(body)!["MediaSource"]!;
            recorder.Note($"{title}: {(int)response.StatusCode}, protocol {opened["Protocol"]}, fetched {(fetched.Length == 0 ? "nothing" : fetched)}");
            return opened["LiveStreamId"]?.GetValue<string>();
        }

        async Task CloseAsync(string? liveStreamId)
        {
            if (liveStreamId is not null)
            {
                using (await client.PostAsync(new Uri($"/LiveStreams/Close?liveStreamId={Uri.EscapeDataString(liveStreamId)}", UriKind.Relative), null, token))
                {
                }
            }
        }

        recorder.Note("-- each profile of Stream One, opened and closed");
        var one = Channel("21.1");
        foreach (var source in await SourcesAsync(one))
        {
            var profile = source!["Id"]!.GetValue<string>().Split('_')[0];
            await CloseAsync(await OpenAsync(profile, one, source));
        }

        recorder.Note("-- two streams at once on a tuner limited to one");
        var first = await OpenAsync("Stream One, native", one, (await SourcesAsync(one)).First(s => s!["Id"]!.GetValue<string>().StartsWith("native_", StringComparison.Ordinal))!);
        var two = Channel("22.1");
        var second = await OpenAsync("Stream Two, native, while Stream One is open", two, (await SourcesAsync(two)).First(s => s!["Id"]!.GetValue<string>().StartsWith("native_", StringComparison.Ordinal))!);
        await CloseAsync(first);
        await CloseAsync(second);
        var third = await OpenAsync("Stream Two, native, after Stream One was closed", two, (await SourcesAsync(two)).First(s => s!["Id"]!.GetValue<string>().StartsWith("native_", StringComparison.Ordinal))!);
        await CloseAsync(third);

        recorder.Note("-- the model that does not transcode");
        var plain = Channel("31.1");
        foreach (var source in await SourcesAsync(plain))
        {
            await CloseAsync(await OpenAsync(source!["Id"]!.GetValue<string>().Split('_')[0], plain, source));
        }

        recorder.Verify(Suite, "flow-hdhomerun-streams");
    }
}
