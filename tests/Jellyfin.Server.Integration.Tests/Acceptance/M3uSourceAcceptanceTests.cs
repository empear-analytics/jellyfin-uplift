using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Jellyfin.LiveTv.Guide;
using SkiaSharp;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Acceptance tests for M3U tuners: a playlist fetched over HTTP whose entries give the channel
/// number and name in every way the parser knows (attributes, the name, the url) and in ways it
/// rejects, with logos; a local playlist on a tuner that loops its streams, limits its tuners
/// and sends its own user agent; playlists that are not there; and the media sources the
/// channels offer: protocol, remote or local, manifests, headers and the tuner's options.
/// </summary>
/// <remarks>
/// Streams are never opened (an M3U stream is probed with ffprobe when opened). Stream hosts are
/// IP literals, local (127.0.0.1) or in a documentation range (203.0.113.0/24), because a host
/// name would be looked up in DNS to decide whether it is local. Logos are served by the
/// upstream stub. A class of its own. Set JELLYFIN_ACCEPTANCE_RECORD=1 to (re)record.
/// </remarks>
public sealed class M3uSourceAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "M3uSources";

    private const string Remote = """
        #EXTM3U x-tvg-url="http://upstream.acceptance.test/files/none.xml"
        #EXTINF:-1 tvg-chno="101" tvg-logo="http://upstream.acceptance.test/files/m3usources-logo.jpg" group-title="Remote",Remote Stream
        http://203.0.113.5/live/remote.ts
        #EXTINF:-1 tvg-id="102" logo="http://upstream.acceptance.test/files/m3usources-nologo.png",Local Manifest
        http://127.0.0.1:8080/live/local.m3u8?token=abc
        #EXTINF:-1 tvg-id="m3u.news" channel-id="103",103 Number In Name
        https://203.0.113.6/dash/manifest.mpd
        #EXTINF:-1 channel-id="chan-x",104. Dotted Number - Dash
        rtsp://203.0.113.7/stream
        #EXTINF:-1 tvg-chno="0",Number From Url
        http://203.0.113.8/live/105.ts
        #EXTINF:-1 tvg-chno="-1" tvg-name="Name From Attribute",
        udp://203.0.113.9:1234
        #EXTINF:-1 tvg-id="only-id",
        rtp://203.0.113.10:5004
        #EXTINF:-1 tvg-chno="106" tvg-id="shared.id",Shared Id Remote
        http://203.0.113.12/live/shared.ts
        # a comment between entries
        #EXTINF:-1,Not A Stream Url
        file:///srv/live/local.ts
        #EXTINF:-1,Relative Url
        live/relative.ts

        http://203.0.113.13/live/without-extinf.ts
        """;

    private const string Local = """
        #EXTM3U
        #EXTINF:-1 tvg-chno="201",Looping Stream
        http://203.0.113.20/live/loop.ts
        #EXTINF:-1 tvg-chno="202" tvg-id="shared.id",Shared Id Local
        http://203.0.113.21/live/shared.ts
        """;

    private readonly AcceptanceApplicationFactory _factory;

    public M3uSourceAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task M3uSources_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();

        using (var bitmap = new SKBitmap(32, 32))
        {
            bitmap.Erase(SKColors.SteelBlue);
            using var data = bitmap.Encode(SKEncodedImageFormat.Jpeg, 90);
            UpstreamStub.Files["m3usources-logo.jpg"] = (data.ToArray(), "image/jpeg");
        }

        UpstreamStub.Files["m3usources-remote.m3u"] = (Encoding.UTF8.GetBytes(Remote.ReplaceLineEndings("\n")), "audio/x-mpegurl");
        var folder = Path.Combine(_factory.Root, "m3usources");
        Directory.CreateDirectory(folder);
        var local = Path.Combine(folder, "local.m3u");
        await File.WriteAllTextAsync(local, Local.ReplaceLineEndings("\n"), token);

        async Task AddAsync(string title, string json)
        {
            using var response = await client.PostAsync(new Uri("/LiveTv/TunerHosts", UriKind.Relative), new StringContent(json, Encoding.UTF8, "application/json"), token);
            recorder.Note($"add {title}: {(int)response.StatusCode} {response.StatusCode}");
        }

        await AddAsync("the remote playlist", $$"""{"Type":"m3u","Url":"{{UpstreamStub.FilesUrl}}m3usources-remote.m3u","FriendlyName":"Remote M3U","TunerCount":0}""");
        await AddAsync("the local playlist", $$"""{"Type":"m3u","Url":{{JsonSerializer.Serialize(local)}},"FriendlyName":"Local M3U","TunerCount":1,"EnableStreamLooping":true,"UserAgent":"Acceptance Agent/1.0","IgnoreDts":true,"ReadAtNativeFramerate":true,"AllowFmp4TranscodingContainer":true,"AllowStreamSharing":false,"FallbackMaxStreamingBitrate":4000000}""");
        await AddAsync("a missing remote playlist", $$"""{"Type":"m3u","Url":"{{UpstreamStub.FilesUrl}}m3usources-missing.m3u","FriendlyName":"Missing M3U"}""");
        await AddAsync("a missing local playlist", $$"""{"Type":"m3u","Url":{{JsonSerializer.Serialize(Path.Combine(folder, "missing.m3u"))}},"FriendlyName":"Missing Local M3U"}""");

        await _factory.WhileRefreshingAsync(() => _factory.RunTaskAsync<RefreshGuideScheduledTask>());
        var channels = JsonNode.Parse(await client.GetStringAsync($"/LiveTv/Channels?userId={user}", token))!["Items"]!.AsArray()
            .OrderBy(c => c!["Number"]?.ToString() ?? string.Empty, StringComparer.Ordinal)
            .ThenBy(c => c!["Name"]?.ToString() ?? string.Empty, StringComparer.Ordinal)
            .ToList();
        recorder.Note($"{channels.Count} channels");
        foreach (var channel in channels)
        {
            var images = string.Join("+", (channel!["ImageTags"] as JsonObject ?? []).Select(t => t.Key));
            recorder.Note($"channel {channel["Number"]?.ToString() ?? "-"} \"{channel["Name"]?.ToString() ?? "-"}\" images [{images}]");

            using var response = await client.PostAsync(new Uri($"/Items/{channel["Id"]}/PlaybackInfo?userId={user}", UriKind.Relative), new StringContent("{}", Encoding.UTF8, "application/json"), token);
            var text = await response.Content.ReadAsStringAsync(token);
            if (!response.IsSuccessStatusCode)
            {
                recorder.Note($"  playback info: {(int)response.StatusCode} {response.StatusCode}");
                continue;
            }

            foreach (var source in JsonNode.Parse(text)!["MediaSources"]!.AsArray())
            {
                var headers = string.Join(", ", (source!["RequiredHttpHeaders"] as JsonObject ?? []).Select(h => $"{h.Key}={h.Value}"));
                recorder.Note($"  {source["Protocol"]} {source["Path"]}: remote {source["IsRemote"]}, direct play {source["SupportsDirectPlay"]}, direct stream {source["SupportsDirectStream"]}, transcoding {source["SupportsTranscoding"]}, looping {source["RequiresLooping"]}, native framerate {source["ReadAtNativeFramerate"]}, ignore dts {source["IgnoreDts"]}, most compatible {source["UseMostCompatibleTranscodingProfile"]}, fallback bitrate {source["FallbackMaxStreamingBitrate"]?.ToString() ?? "-"}, bitrate {source["Bitrate"]?.ToString() ?? "-"}, streams {source["MediaStreams"]!.AsArray().Count}, headers [{headers}]");
            }
        }

        recorder.Note("asked upstream: " + string.Join(", ", _factory.Upstream.Requests.Where(r => r.Contains("m3usources", StringComparison.Ordinal)).Distinct().Order(StringComparer.Ordinal)));
        recorder.Verify(Suite, "flow-m3u-sources");
    }
}
