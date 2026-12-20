using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Session;
using MediaBrowser.Controller.Streaming;
using MediaBrowser.MediaEncoding.Encoder;
using MediaBrowser.MediaEncoding.Transcoding;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.MediaInfo;
using MediaBrowser.Model.Session;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// What the server's transcode manager does when it starts ffmpeg: the log file it opens for each
/// kind of output (a video transcode, a video and audio copy, a video copy with the audio
/// transcoded, an audio transcode and an audio copy); a user who may not transcode video, over
/// HTTP and, as the API already turns that into a copy, in process; an ffmpeg that cannot be
/// started; and a long-running transcode with throttling off and on, and a short one with
/// throttling on, each followed by a playback start. Recorded: each request's status, the name
/// prefix of each new ffmpeg log file and whether it opens with the media source and the command
/// line, the job left for the play session, and for the running transcodes the throttler, the
/// progress the job took from ffmpeg's line, the session's transcoding bitrate and whether the
/// playback start pinged the job.
/// </summary>
/// <remarks>
/// The ffmpeg and ffprobe are the stand-ins of <see cref="StandInFfmpegAcceptanceTests"/>: the
/// stand-in prints one progress line and writes "transcoded &lt;input name&gt;", or waits for the
/// "q" the server sends to stop it ("hold"). The ffmpeg that cannot be started is a text file put
/// in as the encoder path for one request.
/// </remarks>
public sealed class TranscodeStartsAcceptanceTests : IClassFixture<TranscodeStartsAcceptanceTests.TranscodeStartsFactory>
{
    private const string Suite = "TranscodeStarts";

    private const string ViewerHeader = "MediaBrowser Client=\"Jellyfin.Server%20Integration%20Tests\", DeviceId=\"transcode-viewer\", Device=\"Viewer\", Version=\"10.8.0\"";

    private readonly TranscodeStartsFactory _factory;

    public TranscodeStartsAcceptanceTests(TranscodeStartsFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task TranscodeStarts_MatchRecording()
    {
        var tools = await StandInFfmpegAcceptanceTests.PrepareAsync(_factory);
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        recorder.Note($"stand-in ffmpeg taken: {StandInFfmpegAcceptanceTests.Activate(_factory, tools)}");
        recorder.Note($"transcode manager: {_factory.Services.GetRequiredService<ITranscodeManager>().GetType().Name}");
        var transcodes = _factory.Services.GetRequiredService<ITranscodeManager>();
        var encoder = _factory.Services.GetRequiredService<IMediaEncoder>();
        var logs = _factory.Services.GetRequiredService<IApplicationPaths>().LogDirectoryPath;
        var admin = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "transcode-starts-" + Path.GetFileName(_factory.Root));
        var realPath = encoder.EncoderPath;
        var notAProgram = Path.Combine(root, "not-ffmpeg.txt");

        void Movie(string name, string mode, int seconds)
        {
            var relative = $"movies/{name}/{name}.mkv";
            OfflineLibraries.Write(root, relative);
            OfflineLibraries.Write(root, relative + ".transcode", mode);
            OfflineLibraries.Write(root, relative + ".probe.json", $$"""
                { "streams": [
                  { "index": 0, "codec_name": "h264", "codec_type": "video", "width": 1280, "height": 720, "r_frame_rate": "24/1", "avg_frame_rate": "24/1", "pix_fmt": "yuv420p", "profile": "High", "level": 41 },
                  { "index": 1, "codec_name": "aac", "codec_type": "audio", "channels": 2, "sample_rate": "48000", "tags": { "language": "eng" } } ],
                  "format": { "format_name": "matroska,webm", "duration": "{{seconds}}", "bit_rate": "4000000" } }
                """);
        }

        Movie("Plain (2020)", "ok", 60);
        Movie("Long (2021)", "hold", 600);
        Movie("Short (2022)", "hold", 60);
        OfflineLibraries.Write(root, "music/Artist/Album/01 - Song.flac", TaggedAudioAcceptanceTests.Flac([("TITLE", "Song"), ("ARTIST", "Artist"), ("ALBUM", "Album")]));
        OfflineLibraries.Write(root, "music/Artist/Album/01 - Song.flac.transcode", "ok");
        OfflineLibraries.Write(root, "music/Artist/Album/01 - Song.flac.probe.json", """
            { "streams": [ { "index": 0, "codec_name": "flac", "codec_type": "audio", "channels": 2, "sample_rate": "44100" } ],
              "format": { "format_name": "flac", "duration": "60", "bit_rate": "900000", "tags": { "TITLE": "Song", "ARTIST": "Artist", "ALBUM": "Album" } } }
            """);

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Transcode Start Movies", "movies", Path.Combine(root, "movies"));
        await OfflineLibraries.AddAsync(_factory, client, "Transcode Start Music", "music", Path.Combine(root, "music"));
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var items = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={admin}&recursive=true&includeItemTypes=Movie,Audio&fields=Path", token))!["Items"]!.AsArray()
            .OfType<JsonObject>()
            .Where(m => m["Path"]!.GetValue<string>().StartsWith(root, StringComparison.Ordinal))
            .ToDictionary(m => m["Name"]!.GetValue<string>(), m => m["Id"]!.GetValue<string>(), StringComparer.Ordinal);
        recorder.Note($"items: {string.Join(", ", items.Keys.Order(StringComparer.Ordinal))}");

        string Video(string name, string session, string video, string audio)
            => $"/Videos/{items[name]}/stream.mkv?mediaSourceId={items[name]}&videoCodec={video}&audioCodec={audio}&playSessionId={session}&deviceId=69420";
        string Song(string container, string codec, string session)
            => $"/Audio/{items["Song"]}/stream.{container}?audioCodec={codec}&playSessionId={session}&deviceId=69420";

        recorder.Note("== the log file of each kind of output");
        await StreamAsync(client, "video to hevc, audio aac", Video("Plain (2020)", "hevc", "hevc", "aac"), "hevc");
        await StreamAsync(client, "video h264, audio aac (both as they are)", Video("Plain (2020)", "copy", "h264", "aac"), "copy");
        await StreamAsync(client, "video h264, audio to mp3", Video("Plain (2020)", "mp3", "h264", "mp3"), "mp3");
        await StreamAsync(client, "song to mp3", Song("mp3", "mp3", "song-mp3"), "song-mp3");
        await StreamAsync(client, "song as flac, audio codec copy", Song("flac", "copy", "song-flac"), "song-flac");

        recorder.Note("== a user who may not transcode video");
        var (viewer, viewerId) = await ViewerAsync();
        using (viewer)
        {
            await StreamAsync(viewer, "viewer, video to hevc", Video("Plain (2020)", "viewer-hevc", "hevc", "aac"), "viewer-hevc");
            await StreamAsync(viewer, "viewer, video h264, audio to mp3", Video("Plain (2020)", "viewer-mp3", "h264", "mp3"), "viewer-mp3");
        }

        // The API already turns the viewer's transcode into a copy; the transcode manager's own
        // check is reached in process, with a stream state that asks for hevc.
        var output = Path.Combine(root, "denied", "denied.mkv");
        var sessions = _factory.Services.GetRequiredService<ISessionManager>();
        sessions.ReportTranscodingInfo("69420", new TranscodingInfo { VideoCodec = "hevc", AudioCodec = "aac" });
        recorder.Note($"in process, the session's transcoding info set beforehand: {await TranscodingInfoAsync()}");
        using (var state = new StreamState(_factory.Services.GetRequiredService<IMediaSourceManager>(), TranscodingJobType.Progressive, transcodes)
        {
            MediaSource = new MediaSourceInfo { Id = "denied", Path = Path.Combine(root, "movies", "Plain (2020)", "Plain (2020).mkv"), Protocol = MediaProtocol.File },
            Request = new VideoRequestDto { DeviceId = "69420", PlaySessionId = "denied" },
            OutputVideoCodec = "hevc",
        })
        using (var cancel = new CancellationTokenSource())
        {
            try
            {
                await transcodes.StartFfMpeg(state, output, "-i in out", viewerId, TranscodingJobType.Progressive, cancel);
                recorder.Note("in process, viewer, video to hevc: started");
            }
            catch (ArgumentException ex)
            {
                recorder.Note($"in process, viewer, video to hevc: {ex.GetType().Name}: {ex.Message}");
            }
        }

        recorder.Note($"  output folder made: {Directory.Exists(Path.GetDirectoryName(output))}; job left: {(transcodes.GetTranscodingJob("denied") is null ? "none" : "one")}; session's transcoding info: {await TranscodingInfoAsync()}");

        recorder.Note("== an ffmpeg that cannot be started");
        var pathField = typeof(MediaEncoder).GetField("_ffmpegPath", BindingFlags.Instance | BindingFlags.NonPublic)!;
        await File.WriteAllTextAsync(notAProgram, "not a program", token);
        pathField.SetValue(encoder, notAProgram);
        try
        {
            await StreamAsync(client, "video to hevc", Video("Plain (2020)", "unstartable", "hevc", "aac") + "&maxWidth=640", "unstartable");
        }
        finally
        {
            pathField.SetValue(encoder, realPath);
        }

        recorder.Note("== transcodes that keep running");
        await HeldAsync("Long (2021)", "long-unthrottled", throttling: false);
        await HeldAsync("Long (2021)", "long-throttled", throttling: true);
        await HeldAsync("Short (2022)", "short-throttled", throttling: true);

        recorder.Verify(Suite, "flow-transcode-starts");

        async Task StreamAsync(HttpClient streamer, string title, string url, string session)
        {
            var before = FfmpegLogs();
            using var response = await streamer.GetAsync(new Uri(url, UriKind.Relative), token);
            var body = await response.Content.ReadAsStringAsync(token);
            var shown = response.IsSuccessStatusCode ? $"\"{body.Trim()}\"" : $"{body.Length} bytes";
            recorder.Note($"{title}: {(int)response.StatusCode}, {shown}");
            recorder.Note($"  ffmpeg logs: {LogsSince(before)}");
            recorder.Note($"  job left for the play session: {(transcodes.GetTranscodingJob(session) is { } job ? (job.HasExited ? "one, exited" : "one, running") : "none")}");
        }

        async Task HeldAsync(string name, string session, bool throttling)
        {
            await SetThrottlingAsync(throttling);
            var before = FfmpegLogs();
            var url = Video(name, session, "hevc", "aac");
            using var held = await client.GetAsync(new Uri(url, UriKind.Relative), HttpCompletionOption.ResponseHeadersRead, token);
            recorder.Note($"{name} as {session}: {(int)held.StatusCode}");
            recorder.Note($"  ffmpeg logs: {LogsSince(before)}");
            var job = transcodes.GetTranscodingJob(session);
            if (job is null)
            {
                recorder.Note("  no job");
                return;
            }

            recorder.Note($"  throttler: {(job.TranscodingThrottler is null ? "none" : "started")}");
            for (var attempt = 0; attempt < 100 && job.TranscodingPositionTicks is null; attempt++)
            {
                await Task.Delay(50, token);
            }

            recorder.Note($"  progress taken from ffmpeg: position {Show(job.TranscodingPositionTicks is { } ticks ? TimeSpan.FromTicks(ticks) : (TimeSpan?)null)}, framerate {Show(job.Framerate)}, bytes {Show(job.BytesTranscoded)}, bitrate {Show(job.BitRate)}, complete {Show(job.CompletionPercentage)}");
            var listed = JsonNode.Parse(await client.GetStringAsync("/Sessions?deviceId=69420", token))!.AsArray();
            var info = listed.Select(s => s!["TranscodingInfo"]).FirstOrDefault(i => i is not null);
            recorder.Note($"  session transcoding bitrate: {info?["Bitrate"]?.ToJsonString() ?? "none"}");

            var pinged = job.LastPingDate;
            recorder.Note($"  ping timeout before the playback start: {job.PingTimeout}");
            var start = new JsonObject { ["ItemId"] = items[name], ["MediaSourceId"] = items[name], ["PlaySessionId"] = session, ["PlayMethod"] = "Transcode" };
            using (var content = new StringContent(start.ToJsonString(), Encoding.UTF8, "application/json"))
            using (var started = await client.PostAsync(new Uri("/Sessions/Playing", UriKind.Relative), content, token))
            {
                // The playback start event is queued: wait for the job to take the ping.
                for (var attempt = 0; attempt < 60 && job.LastPingDate == pinged; attempt++)
                {
                    await Task.Delay(50, token);
                }

                recorder.Note($"  playback start: {(int)started.StatusCode}; the job was pinged: {job.LastPingDate > pinged}, ping timeout {job.PingTimeout}");
            }

            using (var stop = await client.DeleteAsync(new Uri($"/Videos/ActiveEncodings?deviceId=69420&playSessionId={session}", UriKind.Relative), token))
            {
                recorder.Note($"  stop the encoding: {(int)stop.StatusCode}");
            }

            recorder.Note($"  body: \"{(await held.Content.ReadAsStringAsync(token)).Trim()}\"");
        }

        async Task SetThrottlingAsync(bool enabled)
        {
            var options = JsonNode.Parse(await client.GetStringAsync("/System/Configuration/encoding", token))!.AsObject();
            options["EnableThrottling"] = enabled;
            using var content = new StringContent(options.ToJsonString(), Encoding.UTF8, "application/json");
            using var response = await client.PostAsync(new Uri("/System/Configuration/encoding", UriKind.Relative), content, token);
            recorder.Note($"throttling {(enabled ? "on" : "off")}: {(int)response.StatusCode}");
        }

        async Task<string> TranscodingInfoAsync()
        {
            var listed = JsonNode.Parse(await client.GetStringAsync("/Sessions?deviceId=69420", token))!.AsArray();
            var info = listed.Select(s => s!["TranscodingInfo"]).FirstOrDefault(i => i is not null);
            return info is null ? "none" : $"video {info["VideoCodec"]}, audio {info["AudioCodec"]}";
        }

        async Task<(HttpClient Client, Guid Id)> ViewerAsync()
        {
            using var created = await client.PostAsync(new Uri("/Users/New", UriKind.Relative), Json(new JsonObject { ["Name"] = "Transcode Viewer", ["Password"] = "viewer-secret" }), token);
            var id = JsonNode.Parse(await created.Content.ReadAsStringAsync(token))!["Id"]!.GetValue<string>();
            var policy = JsonNode.Parse(await client.GetStringAsync($"/Users/{id}", token))!["Policy"]!.AsObject();
            policy["EnableVideoPlaybackTranscoding"] = false;
            policy["EnablePlaybackRemuxing"] = true;
            policy["EnableAllFolders"] = true;
            using var updated = await client.PostAsync(new Uri($"/Users/{id}/Policy", UriKind.Relative), Json(policy), token);
            var viewer = _factory.CreateClient();
            viewer.DefaultRequestHeaders.Add(AuthHelper.AuthHeaderName, ViewerHeader);
            using var signedIn = await viewer.PostAsync(new Uri("/Users/AuthenticateByName", UriKind.Relative), Json(new JsonObject { ["Username"] = "Transcode Viewer", ["Pw"] = "viewer-secret" }), token);
            var access = JsonNode.Parse(await signedIn.Content.ReadAsStringAsync(token))!["AccessToken"]!.GetValue<string>();
            viewer.DefaultRequestHeaders.Remove(AuthHelper.AuthHeaderName);
            viewer.DefaultRequestHeaders.Add(AuthHelper.AuthHeaderName, ViewerHeader + $", Token={access}");
            recorder.Note($"viewer made: {(int)created.StatusCode}, video transcoding off: {(int)updated.StatusCode}, signed in: {(int)signedIn.StatusCode}");
            return (viewer, Guid.Parse(id));
        }

        HashSet<string> FfmpegLogs() => Directory.EnumerateFiles(logs, "FFmpeg.*").ToHashSet(StringComparer.Ordinal);

        string LogsSince(HashSet<string> before)
        {
            var fresh = FfmpegLogs().Except(before).Order(StringComparer.Ordinal).ToList();
            if (fresh.Count == 0)
            {
                return "none";
            }

            return string.Join("; ", fresh.Select(f =>
            {
                var name = Path.GetFileName(f);
                var text = ReadShared(f);
                var commandLine = Environment.NewLine + Environment.NewLine + realPath + " ";
                return $"{name[..(name.IndexOf('-', StringComparison.Ordinal) + 1)]}, opens with the media source: {text.StartsWith("{\"Protocol\"", StringComparison.Ordinal)}, then the command line: {text.Contains("}" + commandLine, StringComparison.Ordinal) || text.Contains("}" + Environment.NewLine + Environment.NewLine + notAProgram + " ", StringComparison.Ordinal)}";
            }));
        }
    }

    private static StringContent Json(JsonNode body) => new(body.ToJsonString(), Encoding.UTF8, "application/json");

    private static string ReadShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static string Show<T>(T? value)
        where T : struct
        => value switch
        {
            null => "-",
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => value.Value.ToString() ?? "-",
        };

#pragma warning disable CA1034 // Nested types should not be visible: the fixture belongs to this suite alone.
    /// <summary>
    /// The acceptance server of this suite alone: it takes the stand-in for ffmpeg as its ffmpeg, and
    /// the server's own transcode manager in place of the recording one.
    /// </summary>
    public sealed class TranscodeStartsFactory : AcceptanceApplicationFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services => services.AddSingleton<ITranscodeManager>(sp => sp.GetRequiredService<TranscodeManager>()));
        }
    }
#pragma warning restore CA1034
}
