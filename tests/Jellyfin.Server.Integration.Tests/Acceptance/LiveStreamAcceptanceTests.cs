using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.LiveTv.Guide;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.LiveTv;
using MediaBrowser.Model.MediaInfo;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Acceptance tests for opening and closing live streams: a channel whose stream is opened,
/// shared by a second consumer and by playback info that opens it, read through the live
/// stream file endpoint and closed consumer by consumer; a channel whose tuner is busy, one
/// whose stream is not found, one whose streams are not known, and bad tokens and ids.
/// </summary>
/// <remarks>
/// The server gets a tuner of its own, internal to this assembly (the test server loads its
/// public types as plugins). Its live streams are in memory and describe their streams, so the
/// server does not probe them (no ffprobe). Set JELLYFIN_ACCEPTANCE_RECORD=1 to (re)record.
/// </remarks>
public sealed class LiveStreamAcceptanceTests : IClassFixture<LiveStreamAcceptanceTests.StreamTunerFactory>
{
    private const string Suite = "LiveStreams";

    private readonly StreamTunerFactory _factory;

    public LiveStreamAcceptanceTests(StreamTunerFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task LiveStreams_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();

        await _factory.RunTaskAsync<RefreshGuideScheduledTask>();
        var channels = JsonNode.Parse(await client.GetStringAsync($"/LiveTv/Channels?userId={user}", token))!["Items"]!.AsArray();
        recorder.Note("channels: " + string.Join(", ", channels.Select(c => $"{c!["Number"]} {c["Name"]}")));
        string Channel(string name) => channels.First(c => c!["Name"]!.GetValue<string>() == name)!["Id"]!.GetValue<string>();

        async Task<JsonNode?> PostAsync(string title, string url, string body = "{}")
        {
            using var response = await client.PostAsync(new Uri(url, UriKind.Relative), new StringContent(body, Encoding.UTF8, "application/json"), token);
            recorder.Note($"{title}: {(int)response.StatusCode} {response.StatusCode}");
            var text = await response.Content.ReadAsStringAsync(token);
            return response.IsSuccessStatusCode && text.Length > 0 ? JsonNode.Parse(text) : null;
        }

        string Describe(JsonNode? source)
        {
            if (source is null)
            {
                return "-";
            }

            var streams = string.Join("+", source["MediaStreams"]!.AsArray().Select(s => $"{s!["Type"]}#{s["Index"]}:{s["Codec"]?.ToString() ?? "?"}"));
            return $"container {source["Container"]}, protocol {source["Protocol"]}, opening {source["RequiresOpening"]}, closing {source["RequiresClosing"]}, open token {(source["OpenToken"] is null ? "no" : "yes")}, live stream id {(source["LiveStreamId"] is null ? "no" : "yes")}, direct stream {source["SupportsDirectStream"]}, transcoding {source["SupportsTranscoding"]}, streams {streams}, default audio {source["DefaultAudioStreamIndex"]?.ToString() ?? "-"}";
        }

        // Playback info without opening gives the token to open with.
        var one = Channel("Stream One");
        var info = await PostAsync("playback info", $"/Items/{one}/PlaybackInfo?userId={user}");
        var source = info!["MediaSources"]![0]!;
        recorder.Note("before opening: " + Describe(source));
        var openToken = Uri.EscapeDataString(source["OpenToken"]!.GetValue<string>());

        var first = await PostAsync("open", $"/LiveStreams/Open?openToken={openToken}&userId={user}&itemId={one}");
        recorder.Note("opened: " + Describe(first?["MediaSource"]));
        var firstId = first!["MediaSource"]!["LiveStreamId"]!.GetValue<string>();
        var second = await PostAsync("open again", $"/LiveStreams/Open?openToken={openToken}&userId={user}&itemId={one}");
        var secondId = second?["MediaSource"]?["LiveStreamId"]?.GetValue<string>();
        recorder.Note($"the second consumer shares the stream: {secondId == firstId}");
        var auto = await PostAsync("playback info that opens", $"/Items/{one}/PlaybackInfo?userId={user}&autoOpenLiveStream=true");
        var autoId = auto?["MediaSources"]?[0]?["LiveStreamId"]?.GetValue<string>();
        recorder.Note($"playback info shares it too: {autoId == firstId}; " + Describe(auto?["MediaSources"]?[0]));
        recorder.Note($"streams opened by the tuner: {StreamTuner.Opened.Count}");

        // The stream's bytes through the live stream file endpoint.
        var unique = StreamTuner.Opened.First();
        using (var response = await client.GetAsync(new Uri($"/LiveTv/LiveStreamFiles/{unique}/stream.ts", UriKind.Relative), HttpCompletionOption.ResponseHeadersRead, token))
        {
            var buffer = new byte[64];
            var read = response.IsSuccessStatusCode ? await (await response.Content.ReadAsStreamAsync(token)).ReadAsync(buffer, token) : 0;
            recorder.Note($"live stream file: {(int)response.StatusCode} {response.Content.Headers.ContentType}, starts \"{Encoding.ASCII.GetString(buffer, 0, read)}\"");
        }

        using (var response = await client.GetAsync(new Uri("/LiveTv/LiveStreamFiles/nosuch/stream.ts", UriKind.Relative), token))
        {
            recorder.Note($"unknown live stream file: {(int)response.StatusCode} {response.StatusCode}");
        }

        // Closing consumer by consumer: the tuner's stream closes with the last one.
        for (var consumer = 1; consumer <= 3; consumer++)
        {
            await PostAsync($"close ({consumer})", $"/LiveStreams/Close?liveStreamId={Uri.EscapeDataString(firstId)}");
            recorder.Note($"streams closed by the tuner: {StreamTuner.Closed.Count}");
        }

        await PostAsync("close it once more", $"/LiveStreams/Close?liveStreamId={Uri.EscapeDataString(firstId)}");
        await PostAsync("close an unknown stream", "/LiveStreams/Close?liveStreamId=nosuch");

        // A stream whose streams are not known, without probing.
        var unknown = await PostAsync("playback info of a stream with unknown streams", $"/Items/{Channel("Stream Unknown")}/PlaybackInfo?userId={user}&autoOpenLiveStream=true");
        recorder.Note("opened: " + Describe(unknown?["MediaSources"]?[0]));
        var unknownId = unknown?["MediaSources"]?[0]?["LiveStreamId"]?.GetValue<string>();
        if (unknownId is not null)
        {
            await PostAsync("close it", $"/LiveStreams/Close?liveStreamId={Uri.EscapeDataString(unknownId)}");
        }

        // Failures.
        foreach (var name in new[] { "Stream Busy", "Stream Missing" })
        {
            var playback = await PostAsync($"playback info of {name}", $"/Items/{Channel(name)}/PlaybackInfo?userId={user}");
            var token2 = Uri.EscapeDataString(playback!["MediaSources"]![0]!["OpenToken"]!.GetValue<string>());
            await PostAsync($"open {name}", $"/LiveStreams/Open?openToken={token2}&userId={user}");
        }

        await PostAsync("open with a bad token", "/LiveStreams/Open?openToken=nosuch");
        await PostAsync("open with no token", "/LiveStreams/Open");
        recorder.Note($"streams opened by the tuner: {StreamTuner.Opened.Count}, closed: {StreamTuner.Closed.Count}, asked for: {string.Join(", ", StreamTuner.Requests.Order(StringComparer.Ordinal))}");

        recorder.Verify(Suite, "flow-live-streams");
    }

#pragma warning disable CA1034 // The suite's xUnit class fixture; nested to keep it with its only user
    /// <summary>
    /// The acceptance server with <see cref="StreamTuner"/> added.
    /// </summary>
    public sealed class StreamTunerFactory : AcceptanceApplicationFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services => services.AddSingleton<ITunerHost, StreamTuner>());
        }
    }
#pragma warning restore CA1034

    /// <summary>
    /// A tuner whose live streams are in memory: one that opens, one with unknown streams, one
    /// whose tuner is busy and one whose stream is not found.
    /// </summary>
    internal sealed class StreamTuner : ITunerHost
    {
        private static readonly (string Id, string Name, string Number)[] _channels =
        [
            ("one", "Stream One", "41"),
            ("unknown", "Stream Unknown", "42"),
            ("busy", "Stream Busy", "43"),
            ("missing", "Stream Missing", "44"),
        ];

        public static ConcurrentQueue<string> Opened { get; } = new();

        public static ConcurrentQueue<string> Closed { get; } = new();

        public static ConcurrentBag<string> Requests { get; } = [];

        public string Name => "Stream Tuner";

        public string Type => "acceptance-streams";

        public bool IsSupported => true;

        public Task<List<ChannelInfo>> GetChannels(bool enableCache, CancellationToken cancellationToken)
            => Task.FromResult(_channels.Select(c => new ChannelInfo
            {
                Id = "streams_" + c.Id,
                Name = c.Name,
                Number = c.Number,
                ChannelType = ChannelType.TV,
                TunerHostId = "stream-tuner"
            }).ToList());

        public Task<List<MediaSourceInfo>> GetChannelStreamMediaSources(string channelId, CancellationToken cancellationToken)
        {
            if (!channelId.StartsWith("streams_", StringComparison.Ordinal))
            {
                return Task.FromResult(new List<MediaSourceInfo>());
            }

            return Task.FromResult(new List<MediaSourceInfo> { Source(channelId["streams_".Length..]) });
        }

        public async Task<ILiveStream> GetChannelStream(string channelId, string streamId, IList<ILiveStream> currentLiveStreams, CancellationToken cancellationToken)
        {
            if (!channelId.StartsWith("streams_", StringComparison.Ordinal))
            {
                throw new FileNotFoundException();
            }

            var id = channelId["streams_".Length..];
            Requests.Add(id);
            switch (id)
            {
                case "busy":
                    throw new LiveTvConflictException("All tuners are busy");
                case "missing":
                    throw new FileNotFoundException("No such stream");
            }

            // Like the server's own tuners, the tuner opens the stream it hands out.
            var stream = new MemoryLiveStream(Source(id), streamId);
            await stream.Open(cancellationToken);
            return stream;
        }

        public Task<List<TunerHostInfo>> DiscoverDevices(int discoveryDurationMs, CancellationToken cancellationToken)
            => Task.FromResult(new List<TunerHostInfo>());

        public Task Validate(TunerHostInfo info) => Task.CompletedTask;

        private static MediaSourceInfo Source(string id) => new()
        {
            Id = "stream-" + id,
            Path = "memory://" + id,
            Protocol = MediaProtocol.Http,
            Container = "ts",
            RequiresOpening = true,
            RequiresClosing = true,
            IsInfiniteStream = true,
            SupportsProbing = false,
            SupportsDirectStream = true,
            SupportsTranscoding = true,
            MediaStreams = id == "unknown"
                ? [new MediaStream { Type = MediaStreamType.Video, Index = -1 }, new MediaStream { Type = MediaStreamType.Audio, Index = -1 }]
                : [new MediaStream { Type = MediaStreamType.Video, Index = 0, Codec = "h264", Width = 1280, Height = 720 }, new MediaStream { Type = MediaStreamType.Audio, Index = 1, Codec = "aac", Language = "eng", Channels = 2 }]
        };

        private sealed class MemoryLiveStream : ILiveStream, IDirectStreamProvider
        {
            private static readonly byte[] _bytes = Encoding.ASCII.GetBytes("G live bytes from the stream tuner");

            public MemoryLiveStream(MediaSourceInfo source, string streamId)
            {
                MediaSource = source;
                OriginalStreamId = streamId;
                UniqueId = "memorystream" + Guid.NewGuid().ToString("N")[..8];
            }

            public int ConsumerCount { get; set; } = 1;

            public string OriginalStreamId { get; set; }

            public string TunerHostId => "stream-tuner";

            public bool EnableStreamSharing => true;

            public MediaSourceInfo MediaSource { get; set; }

            public string UniqueId { get; }

            public Task Open(CancellationToken openCancellationToken)
            {
                Opened.Enqueue(UniqueId);
                MediaSource.Path = "/LiveTv/LiveStreamFiles/" + UniqueId + "/stream.ts";
                return Task.CompletedTask;
            }

            public Task Close()
            {
                Closed.Enqueue(UniqueId);
                return Task.CompletedTask;
            }

            public Stream GetStream() => new MemoryStream(_bytes, writable: false);

            public void Dispose()
            {
            }
        }
    }
}
