using System;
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
/// What the server makes of the media sources a tuner gives for its channels, as a client asks
/// for a channel's playback info: a TV and a radio channel whose source has no streams, a channel
/// whose streams give zero for what is not known, one whose streams have no index, an HTTP source
/// without a path, a channel the tuner has no source for, and one with two sources. Recorded: each
/// answer's media sources and their streams.
/// </summary>
/// <remarks>
/// The tuner opens no streams; nothing here starts one.
/// </remarks>
public sealed class ChannelMediaSourcesAcceptanceTests : IClassFixture<ChannelMediaSourcesAcceptanceTests.SourcesTunerFactory>
{
    private const string Suite = "ChannelMediaSources";

    private static readonly (string Id, string Name, string Number, ChannelType Type)[] TunerChannels =
    [
        ("src.empty", "Empty TV", "61", ChannelType.TV),
        ("src.radio", "Empty Radio", "62", ChannelType.Radio),
        ("src.zeros", "Zeros", "63", ChannelType.TV),
        ("src.unindexed", "Unindexed", "64", ChannelType.TV),
        ("src.http", "Pathless HTTP", "65", ChannelType.TV),
        ("src.none", "No Sources", "66", ChannelType.TV),
        ("src.two", "Two Sources", "67", ChannelType.TV),
    ];

    private readonly SourcesTunerFactory _factory;

    public ChannelMediaSourcesAcceptanceTests(SourcesTunerFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ChannelMediaSources_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        await _factory.RunTaskAsync<RefreshGuideScheduledTask>();

        var channels = JsonNode.Parse(await client.GetStringAsync($"/LiveTv/Channels?userId={user}", token))!["Items"]!.AsArray()
            .Where(c => TunerChannels.Any(t => t.Name == c!["Name"]!.GetValue<string>()))
            .OrderBy(c => c!["Number"]!.GetValue<string>(), StringComparer.Ordinal)
            .ToList();
        recorder.Note("channels: " + string.Join(", ", channels.Select(c => $"{c!["Number"]} {c["Name"]} ({c["Type"]}, {c["ChannelType"]})")));

        static string Stream(JsonNode s)
        {
            var parts = new[] { "Type", "Index", "Codec", "BitRate", "Channels", "AverageFrameRate", "RealFrameRate", "Width", "Height", "SampleRate", "Level", "IsInterlaced", "NalLengthSize" }
                .Where(k => s[k] is not null)
                .Select(k => $"{k}={s[k]}");
            return "{" + string.Join(" ", parts) + "}";
        }

        foreach (var channel in channels)
        {
            var id = channel!["Id"]!.GetValue<string>();
            using var response = await client.PostAsync(new Uri($"/Items/{id}/PlaybackInfo?userId={user}", UriKind.Relative), new StringContent("{}", Encoding.UTF8, "application/json"), token);
            var body = await response.Content.ReadAsStringAsync(token);
            if (!response.IsSuccessStatusCode)
            {
                recorder.Note($"{channel["Name"]}: {(int)response.StatusCode} {response.StatusCode}");
                continue;
            }

            var info = JsonNode.Parse(body)!;
            recorder.Note($"{channel["Name"]}: {(int)response.StatusCode}, error {info["ErrorCode"]?.ToString() ?? "-"}");
            foreach (var source in info["MediaSources"]!.AsArray())
            {
                var path = source!["Path"]?.GetValue<string>();
                var shownPath = path is null ? "-" : path.StartsWith("http://localhost", StringComparison.Ordinal) || path.StartsWith("http://127.0.0.1", StringComparison.Ordinal) ? "the server's local address" : Path.GetFileName(path);
                recorder.Note($"  source {source["Id"]?.ToString() ?? "-"}: protocol {source["Protocol"]}, path {shownPath}, infinite {source["IsInfiniteStream"]}, requires opening {source["RequiresOpening"]}, open token {(source["OpenToken"] is null ? "none" : "set")}, buffer {source["BufferMs"]?.ToString() ?? "-"}, bitrate {source["Bitrate"]?.ToString() ?? "-"}, transcoding {source["SupportsTranscoding"]}, streams {string.Join(" ", source["MediaStreams"]!.AsArray().Select(s => Stream(s!)))}");
            }
        }

        recorder.Verify(Suite, "flow-channel-media-sources");
    }

#pragma warning disable CA1034 // The suite's xUnit class fixture; nested to keep it with its only user
    /// <summary>
    /// The acceptance server with <see cref="SourcesTuner"/> added.
    /// </summary>
    public sealed class SourcesTunerFactory : AcceptanceApplicationFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services => services.AddSingleton<ITunerHost, SourcesTuner>());
        }
    }
#pragma warning restore CA1034

    /// <summary>
    /// A tuner whose channels' media sources are each incomplete in their own way.
    /// </summary>
    internal sealed class SourcesTuner : ITunerHost
    {
        public string Name => "Sources Acceptance Tuner";

        public string Type => "acceptance-sources";

        public bool IsSupported => true;

        public Task<List<ChannelInfo>> GetChannels(bool enableCache, CancellationToken cancellationToken)
            => Task.FromResult(TunerChannels.Select(c => new ChannelInfo
            {
                Id = "acceptance_" + c.Id,
                Name = c.Name,
                Number = c.Number,
                TunerChannelId = c.Id,
                ChannelType = c.Type,
                Path = "/streams/" + c.Id,
                TunerHostId = "acceptance-sources-tuner"
            }).ToList());

        public Task<ILiveStream> GetChannelStream(string channelId, string streamId, IList<ILiveStream> currentLiveStreams, CancellationToken cancellationToken)
            => Task.FromException<ILiveStream>(new FileNotFoundException("The acceptance tuner opens no streams"));

        public Task<List<MediaSourceInfo>> GetChannelStreamMediaSources(string channelId, CancellationToken cancellationToken)
        {
            static MediaSourceInfo Source(string id, MediaProtocol protocol = MediaProtocol.File, string? path = null) => new()
            {
                Id = id,
                Path = path ?? "/streams/" + id + ".ts",
                Protocol = protocol,
                Container = "mpegts",
                RequiresOpening = false,
                SupportsProbing = false,
                SupportsDirectPlay = false,
                SupportsDirectStream = true,
                MediaStreams = []
            };

            var sources = channelId switch
            {
                "acceptance_src.empty" => new List<MediaSourceInfo> { Source("empty") },
                "acceptance_src.radio" => [Source("radio")],
                "acceptance_src.zeros" => [WithStreams(
                    Source("zeros"),
                    new MediaStream { Type = MediaStreamType.Video, Index = 0, Codec = "h264", BitRate = 0, AverageFrameRate = 0, RealFrameRate = 0, Width = 0, Height = 0, Level = 0 },
                    new MediaStream { Type = MediaStreamType.Audio, Index = 1, Codec = "ac3", BitRate = 0, Channels = 0, SampleRate = 0 })],
                "acceptance_src.unindexed" => [WithStreams(
                    Source("unindexed"),
                    new MediaStream { Type = MediaStreamType.Video, Index = -1, Codec = "mpeg2video", BitRate = 8000000, Width = 1920, Height = 1080 },
                    new MediaStream { Type = MediaStreamType.Audio, Index = -1, Codec = "ac3", BitRate = 384000, Channels = 6 })],
                "acceptance_src.http" => [Source("http", MediaProtocol.Http, string.Empty)],
                "acceptance_src.two" => [
                    WithStreams(Source("two-hd"), new MediaStream { Type = MediaStreamType.Video, Index = 0, Codec = "h264", BitRate = 6000000 }, new MediaStream { Type = MediaStreamType.Audio, Index = 1, Codec = "aac", BitRate = 192000 }),
                    WithStreams(Source("two-sd"), new MediaStream { Type = MediaStreamType.Video, Index = 0, Codec = "mpeg2video", BitRate = 3000000 })],
                _ => []
            };
            return Task.FromResult(sources);
        }

        public Task<List<TunerHostInfo>> DiscoverDevices(int discoveryDurationMs, CancellationToken cancellationToken)
            => Task.FromResult(new List<TunerHostInfo>());

        public Task Validate(TunerHostInfo info) => Task.CompletedTask;

        private static MediaSourceInfo WithStreams(MediaSourceInfo source, params MediaStream[] streams)
        {
            source.MediaStreams = streams;
            return source;
        }
    }
}
