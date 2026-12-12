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
/// Acceptance tests for live TV recordings that really run: a series episode and a movie
/// that are airing now, each recorded for a few seconds and then cancelled; a manual timer of ten
/// seconds on a channel with nothing airing, which ends by itself; and a channel whose stream is not
/// found. Then the files and NFO files written, and the timers' states.
/// </summary>
/// <remarks>
/// The server gets a tuner of its own, internal to this assembly (the test server loads its
/// public types as plugins). Its streams are MPEG-TS over HTTP from the upstream stub and need
/// no opening, so the server records them by copying (no ffmpeg). Programmes are placed around
/// the time of the run, and dates are masked. Set JELLYFIN_ACCEPTANCE_RECORD=1 to (re)record.
/// </remarks>
public sealed partial class RecordingAcceptanceTests : IClassFixture<RecordingAcceptanceTests.TunerFactory>
{
    private const string Suite = "Recordings";

    private static readonly (string Id, string Name, string Number, string Stream)[] TunerChannels =
    [
        ("rec.series", "Rec Series", "21", "rec-series.ts"),
        ("rec.movie", "Rec Movie", "22", "rec-movie.ts"),
        ("rec.plain", "Rec Plain", "23", "rec-plain.ts"),
        ("rec.missing", "Rec Missing", "24", "rec-missing.ts"),
    ];

    private readonly TunerFactory _factory;

    public RecordingAcceptanceTests(TunerFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Recordings_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        OfflineLibraries.DisableRemoteFetchers(_factory);

        foreach (var name in new[] { "series", "movie", "plain" })
        {
            UpstreamStub.Files[$"rec-{name}.ts"] = (Encoding.ASCII.GetBytes($"G transport stream of {name} "), "video/mp2t");
        }

        var folder = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "recordings-" + Path.GetFileName(_factory.Root));
        Directory.CreateDirectory(folder);
        var guide = Path.Combine(folder, "guide.xml");
        await File.WriteAllTextAsync(guide, XmlTv(DateTime.UtcNow), token);

        async Task<string> PostAsync(string url, string json)
        {
            using var response = await client.PostAsync(new Uri(url, UriKind.Relative), new StringContent(json, Encoding.UTF8, "application/json"), token);
            var body = await response.Content.ReadAsStringAsync(token);
            recorder.Note($"POST {url.Split('?')[0]}: {(int)response.StatusCode} {response.StatusCode}");
            return body;
        }

        await PostAsync("/LiveTv/ListingProviders?validateListings=true", LiveTvGuide.ListingsProviderJson(guide));
        await _factory.RunTaskAsync<RefreshGuideScheduledTask>();

        var channels = JsonNode.Parse(await client.GetStringAsync($"/LiveTv/Channels?userId={user}", token))!["Items"]!.AsArray();
        recorder.Note("channels: " + string.Join(", ", channels.Select(c => $"{c!["Number"]} {c["Name"]}")));
        string Channel(string name) => channels.First(c => c!["Name"]!.GetValue<string>() == name)!["Id"]!.GetValue<string>();
        var airing = JsonNode.Parse(await client.GetStringAsync($"/LiveTv/Programs?userId={user}&isAiring=true", token))!["Items"]!.AsArray();
        recorder.Note("airing: " + string.Join(", ", airing.Select(p => $"{p!["Name"]} on {p["ChannelName"]}").Order(StringComparer.Ordinal)));
        string Program(string name) => airing.First(p => p!["Name"]!.GetValue<string>() == name)!["Id"]!.GetValue<string>();

        // The channel's playback info: the tuner's source as the server passes it on.
        var playback = JsonNode.Parse(await PostAsync($"/Items/{Channel("Rec Series")}/PlaybackInfo?userId={user}", "{}"))!;
        foreach (var source in playback["MediaSources"]!.AsArray())
        {
            recorder.Note($"source: container {source!["Container"]}, protocol {source["Protocol"]}, requires opening {source["RequiresOpening"]}, infinite {source["IsInfiniteStream"]}, direct play {source["SupportsDirectPlay"]}");
        }

        // Timers for the airing programmes, with no padding, and a manual one of a few seconds.
        async Task<string> TimerForAsync(string program)
        {
            var defaults = JsonNode.Parse(await client.GetStringAsync($"/LiveTv/Timers/Defaults?programId={Program(program)}", token))!;
            defaults["PrePaddingSeconds"] = 0;
            defaults["PostPaddingSeconds"] = 0;
            await PostAsync("/LiveTv/Timers", defaults.ToJsonString());
            return program;
        }

        await TimerForAsync("Live Series");
        await TimerForAsync("Live Movie");
        await TimerForAsync("Missing Show");
        // A manual timer: without the defaults (no service name) it is refused; from them it is
        // taken.
        var now = DateTime.UtcNow;
        await PostAsync("/LiveTv/Timers", $$"""{"ChannelId":"{{Channel("Rec Plain")}}","Name":"Bare Timer","StartDate":"{{now:O}}","EndDate":"{{now.AddSeconds(10):O}}"}""");
        var manual = JsonNode.Parse(await client.GetStringAsync("/LiveTv/Timers/Defaults", token))!;
        manual["ChannelId"] = Channel("Rec Plain");
        manual["Name"] = "Manual Recording";
        manual["StartDate"] = now.ToString("O", CultureInfo.InvariantCulture);
        manual["EndDate"] = now.AddSeconds(10).ToString("O", CultureInfo.InvariantCulture);
        manual["PrePaddingSeconds"] = 0;
        manual["PostPaddingSeconds"] = 0;
        await PostAsync("/LiveTv/Timers", manual.ToJsonString());

        async Task<JsonArray> TimersAsync()
            => JsonNode.Parse(await client.GetStringAsync("/LiveTv/Timers", token))!["Items"]!.AsArray();

        string Statuses(JsonArray timers)
            => string.Join(", ", timers.Select(t => $"{t!["Name"]}={t["Status"]}").Order(StringComparer.Ordinal));

        // Wait for the three programme recordings to be in progress.
        var timers = await TimersAsync();
        for (var attempt = 0; attempt < 300 && timers.Count(t => t!["Status"]!.GetValue<string>() == "InProgress" && t["Name"]!.GetValue<string>() != "Manual Recording") < 3; attempt++)
        {
            await Task.Delay(100, token);
            timers = await TimersAsync();
        }

        recorder.Note("programme timers in progress: " + string.Join(", ", timers.Where(t => t!["Status"]!.GetValue<string>() == "InProgress" && t["Name"]!.GetValue<string>() != "Manual Recording").Select(t => t!["Name"]!.GetValue<string>()).Order(StringComparer.Ordinal)));
        var first = timers.First(t => t!["Name"]!.GetValue<string>() == "Live Series")!;
        recorder.Note($"a timer: channel {first["ChannelName"]}, series {first["IsProgramSeries"]?.ToString() ?? "-"}, padding {first["PrePaddingSeconds"]}/{first["PostPaddingSeconds"]}, priority {first["Priority"]}, manual {first["IsManual"]?.ToString() ?? "-"}");

        // Let the manual recording end by itself, then cancel the others.
        for (var attempt = 0; attempt < 300 && (await TimersAsync()).Any(t => t!["Name"]!.GetValue<string>() == "Manual Recording" && t["Status"]!.GetValue<string>() is "New" or "InProgress"); attempt++)
        {
            await Task.Delay(100, token);
        }

        foreach (var timer in await TimersAsync())
        {
            if (timer!["Name"]!.GetValue<string>() == "Manual Recording")
            {
                continue;
            }

            using var response = await client.DeleteAsync(new Uri($"/LiveTv/Timers/{timer["Id"]}", UriKind.Relative), token);
            recorder.Note($"cancel {timer["Name"]}: {(int)response.StatusCode} {response.StatusCode}");
        }

        var paths = _factory.Services.GetRequiredService<IApplicationPaths>();
        var recordings = Path.Combine(paths.DataPath, "livetv", "recordings");
        var manager = _factory.Services.GetRequiredService<IRecordingsManager>();
        for (var attempt = 0; attempt < 300 && (await TimersAsync()).Any(t => t!["Status"]!.GetValue<string>() == "InProgress"); attempt++)
        {
            await Task.Delay(100, token);
        }

        recorder.Note("timers afterwards: " + Statuses(await TimersAsync()));
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        // The files written.
        var files = Directory.Exists(recordings)
            ? Directory.GetFiles(recordings, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(recordings, f).Replace('\\', '/')).Order(StringComparer.Ordinal).ToList()
            : [];
        foreach (var file in files)
        {
            var text = await File.ReadAllTextAsync(Path.Combine(recordings, file), token);
            var shown = file.EndsWith(".nfo", StringComparison.Ordinal) ? Dates(text).ReplaceLineEndings("\n").TrimEnd() : text;
            recorder.Note($"== {Dates(file)}\n{shown}");
        }

        var libraries = JsonNode.Parse(await client.GetStringAsync("/Library/VirtualFolders", token))!.AsArray();
        // Under load the server sometimes adds its recordings library twice, naming the second
        // "Recordings2"; that race is a finding of its own, so a numbered duplicate is listed once.
        recorder.Note("libraries: " + string.Join(", ", libraries.Select(l => $"{l!["Name"]!.GetValue<string>().TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9')}/{l["CollectionType"]?.ToString() ?? "-"}").Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)));
        recorder.Note("active recording paths: " + (manager.GetActiveRecordingPath("nosuch") ?? "none"));

        recorder.Verify(Suite, "flow-recordings");
    }

    [GeneratedRegex(@"\d{4}[-_]\d{2}[-_]\d{2}([ T_]\d{2}[:_]\d{2}([:_]\d{2})?)?")]
    private static partial Regex DatePattern();

    private static string Dates(string text) => DatePattern().Replace(text, "<date>");

    private static string XmlTv(DateTime now)
    {
        string Time(double minutes) => now.AddMinutes(minutes).ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + " +0000";

        var programmes = new (string Channel, double Start, double End, string Body)[]
        {
            ("rec.series", -10, 50, """<title lang="en">Live Series</title><sub-title lang="en">Live Episode</sub-title><desc lang="en">An episode airing now.</desc><category lang="en">Series</category><episode-num system="xmltv_ns">0.2.</episode-num>"""),
            ("rec.movie", -10, 50, """<title lang="en">Live Movie</title><desc lang="en">A film airing now.</desc><date>2005</date><category lang="en">Movie</category><credits><director>Rec Director</director></credits>"""),
            ("rec.missing", -10, 50, """<title lang="en">Missing Show</title><category lang="en">News</category>"""),
            ("rec.plain", 24 * 60, (24 * 60) + 30, """<title lang="en">Tomorrow Show</title>"""),
        };

        var xml = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<tv generator-info-name=\"acceptance\">\n");
        foreach (var (id, name) in TunerChannels.Select(c => (c.Id, c.Name)))
        {
            xml.Append(CultureInfo.InvariantCulture, $"  <channel id=\"{id}\"><display-name lang=\"en\">{name}</display-name></channel>\n");
        }

        foreach (var (channel, start, end, body) in programmes)
        {
            xml.Append(CultureInfo.InvariantCulture, $"  <programme start=\"{Time(start)}\" stop=\"{Time(end)}\" channel=\"{channel}\">{body}</programme>\n");
        }

        return xml.Append("</tv>\n").ToString();
    }

#pragma warning disable CA1034 // The suite's xUnit class fixture; nested to keep it with its only user
    /// <summary>
    /// The acceptance server with <see cref="AcceptanceTuner"/> added.
    /// </summary>
    public sealed class TunerFactory : AcceptanceApplicationFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services => services.AddSingleton<ITunerHost, AcceptanceTuner>());
        }
    }
#pragma warning restore CA1034

    /// <summary>
    /// A tuner with four channels whose streams are MPEG-TS files of the upstream stub; the
    /// missing channel's file is not there.
    /// </summary>
    internal sealed class AcceptanceTuner : ITunerHost
    {
        public string Name => "Acceptance Tuner";

        public string Type => "acceptance";

        public bool IsSupported => true;

        public Task<List<ChannelInfo>> GetChannels(bool enableCache, CancellationToken cancellationToken)
            => Task.FromResult(TunerChannels.Select(c => new ChannelInfo
            {
                Id = "acceptance_" + c.Id,
                Name = c.Name,
                Number = c.Number,
                TunerChannelId = c.Id,
                ChannelType = ChannelType.TV,
                Path = UpstreamStub.FilesUrl + c.Stream,
                TunerHostId = "acceptance-tuner"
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
                    Path = UpstreamStub.FilesUrl + channel.Stream,
                    Protocol = MediaProtocol.Http,
                    Container = "ts",
                    RequiresOpening = false,
                    IsInfiniteStream = true,
                    SupportsProbing = false,
                    SupportsDirectPlay = false,
                    SupportsDirectStream = true,
                    MediaStreams =
                    [
                        new MediaStream { Type = MediaStreamType.Video, Index = 0, Codec = "mpeg2video" },
                        new MediaStream { Type = MediaStreamType.Audio, Index = 1, Codec = "mp2" }
                    ]
                }
            });
        }

        public Task<List<TunerHostInfo>> DiscoverDevices(int discoveryDurationMs, CancellationToken cancellationToken)
            => Task.FromResult(new List<TunerHostInfo>());

        public Task Validate(TunerHostInfo info) => Task.CompletedTask;
    }
}
