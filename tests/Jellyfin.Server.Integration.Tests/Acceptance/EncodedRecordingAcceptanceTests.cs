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
/// Live TV recordings that the server has to record through ffmpeg, because the tuner's streams
/// are not MPEG-TS: a film airing now, whose ffmpeg keeps running until its timer is cancelled;
/// a manual timer on a channel whose ffmpeg keeps running until the timer's end stops it; and a
/// manual timer on a channel whose ffmpeg fails, which the server retries. A post-processor is
/// configured, and writes a file next to each finished recording. Recorded: the timers' states,
/// and the files.
/// </summary>
/// <remarks>
/// The ffmpeg and ffprobe are the stand-ins of <see cref="StandInFfmpegAcceptanceTests"/>; the
/// stand-in ffmpeg writes "transcoded &lt;input name&gt;" as the recording. The tuner is the one
/// of <see cref="RecordingAcceptanceTests"/> in shape, with other channels. Dates are masked.
/// </remarks>
public sealed partial class EncodedRecordingAcceptanceTests : IClassFixture<EncodedRecordingAcceptanceTests.EncodedTunerFactory>
{
    private const string Suite = "EncodedRecording";

    private static readonly string Sources = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "encoded-recording-sources");

    private static readonly (string Id, string Name, string Number, string Path, MediaProtocol Protocol, string Container)[] TunerChannels =
    [
        ("enc.movie", "Enc Movie", "31", Path.Combine(Sources, "movie.mkv"), MediaProtocol.File, "mkv"),
        ("enc.hold", "Enc Hold", "32", Path.Combine(Sources, "hold.mp4"), MediaProtocol.File, "mp4"),
        ("enc.fail", "Enc Fail", "33", Path.Combine(Sources, "fail.mkv"), MediaProtocol.File, "mkv"),
    ];

    private readonly EncodedTunerFactory _factory;

    public EncodedRecordingAcceptanceTests(EncodedTunerFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task EncodedRecordings_MatchRecording()
    {
        var tools = await StandInFfmpegAcceptanceTests.PrepareAsync(_factory);
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        recorder.Note($"stand-in ffmpeg taken: {StandInFfmpegAcceptanceTests.Activate(_factory, tools)}");
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        OfflineLibraries.DisableRemoteFetchers(_factory);

        OfflineLibraries.Write(Sources, "movie.mkv", "a matroska stream");
        OfflineLibraries.Write(Sources, "movie.mkv.transcode", "hold");
        OfflineLibraries.Write(Sources, "hold.mp4", "an mp4 stream");
        OfflineLibraries.Write(Sources, "hold.mp4.transcode", "hold");
        OfflineLibraries.Write(Sources, "fail.mkv", "a broken stream");
        OfflineLibraries.Write(Sources, "fail.mkv.transcode", "fail");

        var folder = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "encoded-recordings-" + Path.GetFileName(_factory.Root));
        var postProcessor = WritePostProcessor(folder);
        var guide = Path.Combine(folder, "guide.xml");
        await File.WriteAllTextAsync(guide, XmlTv(DateTime.UtcNow), token);

        async Task<string> PostAsync(string url, string json)
        {
            using var response = await client.PostAsync(new Uri(url, UriKind.Relative), new StringContent(json, Encoding.UTF8, "application/json"), token);
            var body = await response.Content.ReadAsStringAsync(token);
            recorder.Note($"POST {url.Split('?')[0]}: {(int)response.StatusCode} {response.StatusCode}");
            return body;
        }

        var liveTv = JsonNode.Parse(await client.GetStringAsync("/System/Configuration/livetv", token))!.AsObject();
        liveTv["RecordingPostProcessor"] = postProcessor;
        liveTv["RecordingPostProcessorArguments"] = "\"{path}\"";
        await PostAsync("/System/Configuration/livetv", liveTv.ToJsonString());

        await PostAsync("/LiveTv/ListingProviders?validateListings=true", LiveTvGuide.ListingsProviderJson(guide));
        await _factory.RunTaskAsync<RefreshGuideScheduledTask>();

        var channels = JsonNode.Parse(await client.GetStringAsync($"/LiveTv/Channels?userId={user}", token))!["Items"]!.AsArray();
        recorder.Note("channels: " + string.Join(", ", channels.Select(c => $"{c!["Number"]} {c["Name"]}")));
        string Channel(string name) => channels.First(c => c!["Name"]!.GetValue<string>() == name)!["Id"]!.GetValue<string>();
        var airing = JsonNode.Parse(await client.GetStringAsync($"/LiveTv/Programs?userId={user}&isAiring=true", token))!["Items"]!.AsArray();
        recorder.Note("airing: " + string.Join(", ", airing.Select(p => $"{p!["Name"]} on {p["ChannelName"]}").Order(StringComparer.Ordinal)));

        var movie = JsonNode.Parse(await client.GetStringAsync($"/LiveTv/Timers/Defaults?programId={airing.First(p => p!["Name"]!.GetValue<string>() == "Encoded Movie")!["Id"]}", token))!;
        movie["PrePaddingSeconds"] = 0;
        movie["PostPaddingSeconds"] = 0;
        await PostAsync("/LiveTv/Timers", movie.ToJsonString());

        var now = DateTime.UtcNow;
        foreach (var (channel, name) in new[] { ("Enc Hold", "Held Recording"), ("Enc Fail", "Failing Recording") })
        {
            var manual = JsonNode.Parse(await client.GetStringAsync("/LiveTv/Timers/Defaults", token))!;
            manual["ChannelId"] = Channel(channel);
            manual["Name"] = name;
            manual["StartDate"] = now.ToString("O", CultureInfo.InvariantCulture);
            manual["EndDate"] = now.AddSeconds(8).ToString("O", CultureInfo.InvariantCulture);
            manual["PrePaddingSeconds"] = 0;
            manual["PostPaddingSeconds"] = 0;
            await PostAsync("/LiveTv/Timers", manual.ToJsonString());
        }

        async Task<JsonArray> TimersAsync()
            => JsonNode.Parse(await client.GetStringAsync("/LiveTv/Timers", token))!["Items"]!.AsArray();

        // Wait for the held recording to be completed by its timer's end, and for the failing one
        // to have failed once: the server then schedules a retry a minute later, which this run
        // does not wait for.
        bool Settled(JsonArray timers)
        {
            bool Retrying(string name) => timers.Any(t => t!["Name"]!.GetValue<string>() == name
                && t["Status"]!.GetValue<string>() == "New"
                && DateTime.Parse(t["StartDate"]!.GetValue<string>(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal) > now.AddSeconds(30));
            var held = timers.FirstOrDefault(t => t!["Name"]!.GetValue<string>() == "Held Recording");
            return (held is null || held["Status"]!.GetValue<string>() is not ("New" or "InProgress")) && Retrying("Failing Recording");
        }

        for (var attempt = 0; attempt < 300 && !Settled(await TimersAsync()); attempt++)
        {
            await Task.Delay(100, token);
        }

        recorder.Note("retries: " + string.Join(", ", (await TimersAsync()).Where(t => t!["Status"]!.GetValue<string>() == "New").Select(t => $"{t!["Name"]} again in about a minute").Order(StringComparer.Ordinal)));

        // The film is still being recorded: cancel its timer, which stops its ffmpeg.
        foreach (var timer in (await TimersAsync()).Where(t => t!["Name"]!.GetValue<string>() == "Encoded Movie"))
        {
            using var response = await client.DeleteAsync(new Uri($"/LiveTv/Timers/{timer!["Id"]}", UriKind.Relative), token);
            recorder.Note($"cancel {timer["Name"]} ({timer["Status"]}): {(int)response.StatusCode} {response.StatusCode}");
        }

        for (var attempt = 0; attempt < 200 && (await TimersAsync()).Any(t => t!["Status"]!.GetValue<string>() == "InProgress"); attempt++)
        {
            await Task.Delay(100, token);
        }

        recorder.Note("timers afterwards: " + string.Join(", ", (await TimersAsync()).Select(t => $"{t!["Name"]}={t["Status"]}").Order(StringComparer.Ordinal)));
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var recordings = Path.Combine(_factory.Services.GetRequiredService<IApplicationPaths>().DataPath, "livetv", "recordings");
        // A timer is marked completed before the post-processor runs, so wait for both files.
        for (var attempt = 0; attempt < 200 && !(Directory.Exists(recordings) && Directory.EnumerateFiles(recordings, "*.post", SearchOption.AllDirectories).Count() >= 2); attempt++)
        {
            await Task.Delay(100, token);
        }

        var files = Directory.Exists(recordings)
            ? Directory.GetFiles(recordings, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(recordings, f).Replace('\\', '/')).Order(StringComparer.Ordinal).ToList()
            : [];
        foreach (var file in files.Where(f => !f.EndsWith(".nfo", StringComparison.Ordinal)))
        {
            recorder.Note($"{Dates(file)}: \"{(await File.ReadAllTextAsync(Path.Combine(recordings, file), token)).Trim()}\"");
        }

        recorder.Note($"NFO files: {files.Count(f => f.EndsWith(".nfo", StringComparison.Ordinal))}");
        recorder.Verify(Suite, "flow-encoded-recordings");
    }

    private static string WritePostProcessor(string folder)
    {
        Directory.CreateDirectory(folder);
        if (OperatingSystem.IsWindows())
        {
            var script = Path.Combine(folder, "post-process.cmd");
            File.WriteAllText(script, "@echo off\r\n>\"%~1.post\" echo post-processed\r\n");
            return script;
        }
        else
        {
            var script = Path.Combine(folder, "post-process");
            File.WriteAllText(script, "#!/bin/sh\necho post-processed > \"$1.post\"\n");
            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            return script;
        }
    }

    [GeneratedRegex(@"\d{4}[-_]\d{2}[-_]\d{2}([ T_]\d{2}[:_]\d{2}([:_]\d{2})?)?")]
    private static partial Regex DatePattern();

    private static string Dates(string text) => DatePattern().Replace(text, "<date>");

    private static string XmlTv(DateTime now)
    {
        string Time(double minutes) => now.AddMinutes(minutes).ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + " +0000";

        var xml = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<tv generator-info-name=\"acceptance\">\n");
        foreach (var (id, name) in TunerChannels.Select(c => (c.Id, c.Name)))
        {
            xml.Append(CultureInfo.InvariantCulture, $"  <channel id=\"{id}\"><display-name lang=\"en\">{name}</display-name></channel>\n");
        }

        xml.Append(CultureInfo.InvariantCulture, $"  <programme start=\"{Time(-10)}\" stop=\"{Time(50)}\" channel=\"enc.movie\"><title lang=\"en\">Encoded Movie</title><date>2010</date><category lang=\"en\">Movie</category></programme>\n");
        return xml.Append("</tv>\n").ToString();
    }

#pragma warning disable CA1034 // The suite's xUnit class fixture; nested to keep it with its only user
    /// <summary>
    /// The acceptance server with <see cref="EncodedTuner"/> added.
    /// </summary>
    public sealed class EncodedTunerFactory : AcceptanceApplicationFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services => services.AddSingleton<ITunerHost, EncodedTuner>());
        }
    }
#pragma warning restore CA1034

    /// <summary>
    /// A tuner with three channels whose streams are not MPEG-TS.
    /// </summary>
    internal sealed class EncodedTuner : ITunerHost
    {
        public string Name => "Encoded Acceptance Tuner";

        public string Type => "acceptance-encoded";

        public bool IsSupported => true;

        public Task<List<ChannelInfo>> GetChannels(bool enableCache, CancellationToken cancellationToken)
            => Task.FromResult(TunerChannels.Select(c => new ChannelInfo
            {
                Id = "acceptance_" + c.Id,
                Name = c.Name,
                Number = c.Number,
                TunerChannelId = c.Id,
                ChannelType = ChannelType.TV,
                Path = c.Path,
                TunerHostId = "acceptance-encoded-tuner"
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
                    Path = channel.Path,
                    Protocol = channel.Protocol,
                    Container = channel.Container,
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
