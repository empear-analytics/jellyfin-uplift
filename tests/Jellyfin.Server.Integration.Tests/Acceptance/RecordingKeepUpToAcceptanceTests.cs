using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.LiveTv.Guide;
using MediaBrowser.Common.Configuration;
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
/// A series recorded with "keep up to one episode": the episode airing now is recorded, and
/// when the next episode starts recording, half a minute later on another channel, the
/// server deletes the first. Recorded: the timers' states and the files in the recordings
/// folder after each episode.
/// </summary>
/// <remarks>
/// The ffmpeg and ffprobe are the stand-ins of <see cref="StandInFfmpegAcceptanceTests"/>; the
/// stand-in ffmpeg writes "transcoded &lt;input name&gt;" as the recording and ends at once, so
/// each recording completes as soon as it starts. The suite waits for the second episode's
/// start, about half a minute. Dates are masked.
/// </remarks>
public sealed partial class RecordingKeepUpToAcceptanceTests : IClassFixture<RecordingKeepUpToAcceptanceTests.KeepTunerFactory>
{
    private const string Suite = "RecordingKeepUpTo";

    private static readonly string Sources = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "recording-keep-sources");

    private static readonly (string Id, string Name, string Number)[] TunerChannels =
    [
        ("keep.one", "Keep One", "61"),
        ("keep.two", "Keep Two", "62"),
    ];

    private readonly KeepTunerFactory _factory;

    public RecordingKeepUpToAcceptanceTests(KeepTunerFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task RecordingKeepUpTo_MatchesRecording()
    {
        var tools = await StandInFfmpegAcceptanceTests.PrepareAsync(_factory);
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        recorder.Note($"stand-in ffmpeg taken: {StandInFfmpegAcceptanceTests.Activate(_factory, tools)}");
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        OfflineLibraries.DisableRemoteFetchers(_factory);

        foreach (var (id, _, _) in TunerChannels)
        {
            OfflineLibraries.Write(Sources, id + ".mkv", "a matroska stream");
            OfflineLibraries.Write(Sources, id + ".mkv.transcode", "hold");
        }

        var folder = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "recording-keep-" + Path.GetFileName(_factory.Root));
        Directory.CreateDirectory(folder);
        var guide = Path.Combine(folder, "guide.xml");
        var now = DateTime.UtcNow;
        await File.WriteAllTextAsync(guide, XmlTv(now), token);

        async Task PostAsync(string url, string json)
        {
            using var response = await client.PostAsync(new Uri(url, UriKind.Relative), new StringContent(json, Encoding.UTF8, "application/json"), token);
            recorder.Note($"POST {url.Split('?')[0]}: {(int)response.StatusCode} {response.StatusCode}");
        }

        await PostAsync("/LiveTv/ListingProviders?validateListings=true", LiveTvGuide.ListingsProviderJson(guide));
        await _factory.RunTaskAsync<RefreshGuideScheduledTask>();

        var programs = JsonNode.Parse(await client.GetStringAsync($"/LiveTv/Programs?userId={user}", token))!["Items"]!.AsArray();
        var first = programs.First(p => p!["EpisodeTitle"]?.GetValue<string>() == "First Part")!["Id"]!.GetValue<string>();
        var series = JsonNode.Parse(await client.GetStringAsync($"/LiveTv/Timers/Defaults?programId={first}", token))!;
        series["RecordAnyChannel"] = true;
        series["RecordAnyTime"] = true;
        series["RecordNewOnly"] = false;
        series["SkipEpisodesInLibrary"] = false;
        series["KeepUpTo"] = 1;
        series["PrePaddingSeconds"] = 0;
        series["PostPaddingSeconds"] = 0;
        await PostAsync("/LiveTv/SeriesTimers", series.ToJsonString());

        async Task<JsonArray> TimersAsync()
            => JsonNode.Parse(await client.GetStringAsync("/LiveTv/Timers", token))!["Items"]!.AsArray();

        var recordings = Path.Combine(_factory.Services.GetRequiredService<IApplicationPaths>().DataPath, "livetv", "recordings");
        List<string> Files() => Directory.Exists(recordings)
            ? Directory.GetFiles(recordings, "*", SearchOption.AllDirectories).Where(f => f.EndsWith(".ts", StringComparison.Ordinal) || f.EndsWith(".mkv", StringComparison.Ordinal) || f.EndsWith(".mp4", StringComparison.Ordinal)).Select(f => Dates(Path.GetRelativePath(recordings, f).Replace('\\', '/'))).Order(StringComparer.Ordinal).ToList()
            : [];

        async Task UntilAsync(Func<Task<bool>> condition, int seconds)
        {
            for (var attempt = 0; attempt < seconds * 10 && !await condition(); attempt++)
            {
                await Task.Delay(100, token);
            }
        }

        string Status(JsonArray timers, string episode) => timers.FirstOrDefault(t => t!["ProgramInfo"]?["EpisodeTitle"]?.GetValue<string>() == episode)?["Status"]?.GetValue<string>() ?? "none";

        // The first part runs for ten seconds from a quarter of a minute on; then its file is there.
        await UntilAsync(async () => Files().Any(f => f.Contains("First Part", StringComparison.Ordinal)) && Status(await TimersAsync(), "First Part") == "none", 60);
        recorder.Note($"-- the first part recorded: second part {Status(await TimersAsync(), "Second Part")}");
        recorder.Note("recordings: " + string.Join(", ", Files()));

        // When the second part starts, the first part's recording is deleted.
        await UntilAsync(async () => Status(await TimersAsync(), "Second Part") == "InProgress" && !Files().Any(f => f.Contains("First Part", StringComparison.Ordinal)), 60);
        recorder.Note($"-- the second part recording: {Status(await TimersAsync(), "Second Part")}");
        recorder.Note($"first part's recording kept: {Files().Any(f => f.Contains("First Part", StringComparison.Ordinal))}");

        // Let the second part end before the server stops. What is left of it is not recorded:
        // whether the library already lists it when it starts depends on timing.
        await UntilAsync(async () => Status(await TimersAsync(), "Second Part") == "none", 60);
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        recorder.Verify(Suite, "flow-recording-keep-up-to");
    }

    [GeneratedRegex(@"\d{4}[-_]\d{2}[-_]\d{2}([ T_]\d{2}[:_]\d{2}([:_]\d{2})?)?")]
    private static partial Regex DatePattern();

    private static string Dates(string text) => DatePattern().Replace(text, "<date>");

    private static string XmlTv(DateTime now)
    {
        string Time(double seconds) => now.AddSeconds(seconds).ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + " +0000";

        var xml = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<tv generator-info-name=\"acceptance\">\n");
        foreach (var (id, name, _) in TunerChannels)
        {
            xml.Append(CultureInfo.InvariantCulture, $"  <channel id=\"{id}\"><display-name lang=\"en\">{name}</display-name></channel>\n");
        }

        xml.Append(CultureInfo.InvariantCulture, $"""
              <programme start="{Time(15)}" stop="{Time(25)}" channel="keep.one"><title lang="en">Kept Show</title><sub-title lang="en">First Part</sub-title><episode-num system="xmltv_ns">0.0.</episode-num><category lang="en">Series</category></programme>
              <programme start="{Time(35)}" stop="{Time(45)}" channel="keep.two"><title lang="en">Kept Show</title><sub-title lang="en">Second Part</sub-title><episode-num system="xmltv_ns">0.1.</episode-num><category lang="en">Series</category></programme>

            """);
        return xml.Append("</tv>\n").ToString();
    }

#pragma warning disable CA1034 // The suite's xUnit class fixture; nested to keep it with its only user
    /// <summary>
    /// The acceptance server with <see cref="KeepTuner"/> added.
    /// </summary>
    public sealed class KeepTunerFactory : AcceptanceApplicationFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services => services.AddSingleton<ITunerHost, KeepTuner>());
        }
    }
#pragma warning restore CA1034

    /// <summary>
    /// A tuner with two channels whose streams are Matroska files.
    /// </summary>
    internal sealed class KeepTuner : ITunerHost
    {
        public string Name => "Keep Acceptance Tuner";

        public string Type => "acceptance-keep";

        public bool IsSupported => true;

        public Task<List<ChannelInfo>> GetChannels(bool enableCache, CancellationToken cancellationToken)
            => Task.FromResult(TunerChannels.Select(c => new ChannelInfo
            {
                Id = "acceptance_" + c.Id,
                Name = c.Name,
                Number = c.Number,
                TunerChannelId = c.Id,
                ChannelType = ChannelType.TV,
                Path = Path.Combine(Sources, c.Id + ".mkv"),
                TunerHostId = "acceptance-keep-tuner"
            }).ToList());

        public Task<ILiveStream> GetChannelStream(string channelId, string streamId, IList<ILiveStream> currentLiveStreams, CancellationToken cancellationToken)
            => Task.FromException<ILiveStream>(new FileNotFoundException("The acceptance tuner opens no streams"));

        public Task<List<MediaSourceInfo>> GetChannelStreamMediaSources(string channelId, CancellationToken cancellationToken)
        {
            var channel = TunerChannels.FirstOrDefault(c => "acceptance_" + c.Id == channelId);
            if (channel.Id is null)
            {
                return Task.FromResult(new List<MediaSourceInfo>());
            }

            return Task.FromResult(new List<MediaSourceInfo>
            {
                new()
                {
                    Id = "source-" + channel.Id,
                    Path = Path.Combine(Sources, channel.Id + ".mkv"),
                    Protocol = MediaProtocol.File,
                    Container = "mkv",
                    RequiresOpening = false,
                    IsInfiniteStream = true,
                    SupportsProbing = false,
                    SupportsDirectPlay = false,
                    SupportsDirectStream = true,
                    MediaStreams =
                    [
                        new MediaStream { Type = MediaStreamType.Video, Index = 0, Codec = "h264" },
                        new MediaStream { Type = MediaStreamType.Audio, Index = 1, Codec = "aac" }
                    ]
                }
            });
        }

        public Task<List<TunerHostInfo>> DiscoverDevices(int discoveryDurationMs, CancellationToken cancellationToken)
            => Task.FromResult(new List<TunerHostInfo>());

        public Task Validate(TunerHostInfo info) => Task.CompletedTask;
    }
}
