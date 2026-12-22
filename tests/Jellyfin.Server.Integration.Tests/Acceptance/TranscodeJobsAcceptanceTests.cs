using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.MediaEncoding.Transcoding;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Progressive transcodes run by the server's own transcode manager, not the recording one the
/// other suites use: a video and an audio file transcoded to the end, one whose ffmpeg fails, a
/// video asked for after a change to the user's policy, and one whose ffmpeg keeps running until the
/// client pings it and then stops the encoding. Recorded: what each stream request answers, the
/// transcoding info of the session while the transcode runs, and the stream's body.
/// </summary>
/// <remarks>
/// The ffmpeg and ffprobe are the stand-ins of <see cref="StandInFfmpegAcceptanceTests"/>; the
/// stand-in ffmpeg writes "transcoded &lt;input name&gt;" as the output.
/// </remarks>
public sealed class TranscodeJobsAcceptanceTests : IClassFixture<TranscodeJobsAcceptanceTests.TranscodeJobsFactory>
{
    private const string Suite = "TranscodeJobs";

    private readonly TranscodeJobsFactory _factory;

    public TranscodeJobsAcceptanceTests(TranscodeJobsFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task TranscodeJobs_MatchRecording()
    {
        var tools = await StandInFfmpegAcceptanceTests.PrepareAsync(_factory);
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        recorder.Note($"stand-in ffmpeg taken: {StandInFfmpegAcceptanceTests.Activate(_factory, tools)}");
        recorder.Note($"transcode manager: {_factory.Services.GetRequiredService<ITranscodeManager>().GetType().Name}");
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "transcodes-" + Path.GetFileName(_factory.Root));

        void Movie(string name, string mode)
        {
            var relative = $"movies/{name}/{name}.mkv";
            OfflineLibraries.Write(root, relative);
            OfflineLibraries.Write(root, relative + ".transcode", mode);
            OfflineLibraries.Write(root, relative + ".probe.json", """
                { "streams": [
                  { "index": 0, "codec_name": "h264", "codec_type": "video", "width": 1280, "height": 720, "r_frame_rate": "24/1", "avg_frame_rate": "24/1", "pix_fmt": "yuv420p", "profile": "High", "level": 41 },
                  { "index": 1, "codec_name": "aac", "codec_type": "audio", "channels": 2, "sample_rate": "48000", "tags": { "language": "eng" } } ],
                  "format": { "format_name": "matroska,webm", "duration": "60", "bit_rate": "4000000" } }
                """);
        }

        Movie("Plain (2020)", "ok");
        Movie("Failing (2021)", "fail");
        Movie("Held (2022)", "hold");
        OfflineLibraries.Write(root, "music/Artist/Album/01 - Song.flac", TaggedAudioAcceptanceTests.Flac([("TITLE", "Song"), ("ARTIST", "Artist"), ("ALBUM", "Album")]));
        OfflineLibraries.Write(root, "music/Artist/Album/01 - Song.flac.transcode", "ok");
        OfflineLibraries.Write(root, "music/Artist/Album/01 - Song.flac.probe.json", """
            { "streams": [ { "index": 0, "codec_name": "flac", "codec_type": "audio", "channels": 2, "sample_rate": "44100" } ],
              "format": { "format_name": "flac", "duration": "60", "bit_rate": "900000", "tags": { "TITLE": "Song", "ARTIST": "Artist", "ALBUM": "Album" } } }
            """);

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Transcode Movies", "movies", Path.Combine(root, "movies"));
        await OfflineLibraries.AddAsync(_factory, client, "Transcode Music", "music", Path.Combine(root, "music"));
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var items = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie,Audio&fields=Path", token))!["Items"]!.AsArray()
            .OfType<JsonObject>()
            .Where(m => m["Path"]!.GetValue<string>().StartsWith(root, StringComparison.Ordinal))
            .ToDictionary(m => m["Name"]!.GetValue<string>(), m => m["Id"]!.GetValue<string>(), StringComparer.Ordinal);
        recorder.Note($"items: {string.Join(", ", items.Keys.Order(StringComparer.Ordinal))}");

        string Video(string name, string session) => $"/Videos/{items[name]}/stream.mkv?mediaSourceId={items[name]}&videoCodec=hevc&audioCodec=aac&playSessionId={session}&deviceId=69420";

        await StreamAsync(client, recorder, "Plain, transcoded", Video("Plain (2020)", "plain"));
        await StreamAsync(client, recorder, "Plain, again", Video("Plain (2020)", "plain"));
        await StreamAsync(client, recorder, "Plain, remuxed", $"/Videos/{items["Plain (2020)"]}/stream.mp4?mediaSourceId={items["Plain (2020)"]}&videoCodec=h264&audioCodec=aac&playSessionId=remux&deviceId=69420");
        await StreamAsync(client, recorder, "Song, to mp3", $"/Audio/{items["Song"]}/stream.mp3?audioCodec=mp3&playSessionId=song&deviceId=69420");
        await StreamAsync(client, recorder, "Song, copied", $"/Audio/{items["Song"]}/stream.flac?audioCodec=flac&playSessionId=songcopy&deviceId=69420");
        await StreamAsync(client, recorder, "Failing", Video("Failing (2021)", "failing"));

        await SetTranscodingAsync(client, recorder, user, false);
        await StreamAsync(client, recorder, "Plain, after the policy change", Video("Plain (2020)", "denied"));
        await StreamAsync(client, recorder, "Plain, after the policy change, at a width not asked for before", Video("Plain (2020)", "denied-new") + "&maxWidth=640");
        await StreamAsync(client, recorder, "Plain, remuxed, after the policy change", $"/Videos/{items["Plain (2020)"]}/stream.mp4?mediaSourceId={items["Plain (2020)"]}&videoCodec=h264&audioCodec=aac&playSessionId=denied-remux&deviceId=69420");
        await SetTranscodingAsync(client, recorder, user, true);

        using (var held = await client.GetAsync(new Uri(Video("Held (2022)", "held"), UriKind.Relative), HttpCompletionOption.ResponseHeadersRead, token))
        {
            recorder.Note($"Held: {(int)held.StatusCode}, {held.Content.Headers.ContentType?.ToString() ?? "-"}");
            recorder.Note($"Held, transcoding info while it runs: {await TranscodingInfoAsync(client, wanted: true)}");
            using (var ping = await client.PostAsync(new Uri("/Sessions/Playing/Ping?playSessionId=held", UriKind.Relative), null, token))
            {
                recorder.Note($"Held, ping: {(int)ping.StatusCode}");
            }

            using (var stop = await client.DeleteAsync(new Uri("/Videos/ActiveEncodings?deviceId=69420&playSessionId=held", UriKind.Relative), token))
            {
                recorder.Note($"Held, stop the encoding: {(int)stop.StatusCode}");
            }

            recorder.Note($"Held, body: \"{(await held.Content.ReadAsStringAsync(token)).Trim()}\"");
        }

        using (var stopNothing = await client.DeleteAsync(new Uri("/Videos/ActiveEncodings?deviceId=69420&playSessionId=nothing", UriKind.Relative), token))
        {
            recorder.Note($"stop an encoding that does not run: {(int)stopNothing.StatusCode}");
        }

        using (var pingNothing = await client.PostAsync(new Uri("/Sessions/Playing/Ping?playSessionId=nothing", UriKind.Relative), null, token))
        {
            recorder.Note($"ping a play session without a transcode: {(int)pingNothing.StatusCode}");
        }

        recorder.Verify(Suite, "flow-transcode-jobs");
    }

    private static async Task StreamAsync(HttpClient client, HttpRecorder recorder, string title, string url)
    {
        using var response = await client.GetAsync(new Uri(url, UriKind.Relative), TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        var shown = response.IsSuccessStatusCode ? $"\"{body.Trim()}\"" : body.Length + " bytes";
        recorder.Note($"{title}: {(int)response.StatusCode}, {response.Content.Headers.ContentType?.ToString() ?? "-"}, {shown}");
    }

    private static async Task<string> TranscodingInfoAsync(HttpClient client, bool wanted)
    {
        var token = TestContext.Current.CancellationToken;
        for (var attempt = 0; attempt < 100; attempt++)
        {
            var sessions = JsonNode.Parse(await client.GetStringAsync("/Sessions?deviceId=69420", token))!.AsArray();
            var info = sessions.Select(s => s!["TranscodingInfo"]).FirstOrDefault(i => i is not null);
            if ((info is not null) == wanted)
            {
                return info is null
                    ? "none"
                    : $"video {info["VideoCodec"]}, audio {info["AudioCodec"]}, container {info["Container"]}, video direct {info["IsVideoDirect"]}, audio direct {info["IsAudioDirect"]}, {info["Width"]}x{info["Height"]}, channels {info["AudioChannels"]}, hardware {info["HardwareAccelerationType"]}, reasons {info["TranscodeReasons"]?.ToJsonString() ?? "-"}";
            }

            await Task.Delay(50, token);
        }

        return wanted ? "none within five seconds" : "still there after five seconds";
    }

    private static async Task SetTranscodingAsync(HttpClient client, HttpRecorder recorder, string user, bool allowed)
    {
        var token = TestContext.Current.CancellationToken;
        var policy = JsonNode.Parse(await client.GetStringAsync($"/Users/{user}", token))!["Policy"]!.AsObject();
        policy["EnableVideoPlaybackTranscoding"] = allowed;
        policy["EnablePlaybackRemuxing"] = allowed;
        using var content = new StringContent(policy.ToJsonString(), Encoding.UTF8, "application/json");
        using var response = await client.PostAsync(new Uri($"/Users/{user}/Policy", UriKind.Relative), content, token);
        var stored = JsonNode.Parse(await client.GetStringAsync($"/Users/{user}", token))!["Policy"]!;
        recorder.Note($"video transcoding and remuxing set to {allowed}: {(int)response.StatusCode}, policy now reads transcoding {stored["EnableVideoPlaybackTranscoding"]}, remuxing {stored["EnablePlaybackRemuxing"]}");
    }

#pragma warning disable CA1034 // Nested types should not be visible: the fixture belongs to this suite alone.
    /// <summary>
    /// The acceptance server of this suite alone: it takes the stand-in for ffmpeg as its ffmpeg,
    /// and the server's own transcode manager starts it.
    /// </summary>
    public sealed class TranscodeJobsFactory : AcceptanceApplicationFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services => services.AddSingleton<ITranscodeManager>(sp => sp.GetRequiredService<TranscodeManager>()));
        }
    }
#pragma warning restore CA1034
}
