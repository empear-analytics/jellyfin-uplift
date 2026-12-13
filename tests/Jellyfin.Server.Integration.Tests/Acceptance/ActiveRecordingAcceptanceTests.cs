using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.LiveTv.Guide;
using MediaBrowser.Common.Extensions;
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
/// A Live TV recording while it is still being recorded, beside series timers of two shows: the
/// recording as an item (in the recordings list and on its own), the timers as each filter of the
/// timers list leaves them (active or not, scheduled or not, of a channel, of a series timer), the
/// series timers in each order, and the programmes of a series timer, timed and not. Then the
/// recording's timer is cancelled. Recorded: what each request answers.
/// </summary>
/// <remarks>
/// The ffmpeg and ffprobe are the stand-ins of <see cref="StandInFfmpegAcceptanceTests"/>; the
/// recording's stand-in ffmpeg keeps running until the timer is cancelled. The tuner is the one of
/// <see cref="EncodedRecordingAcceptanceTests"/> in shape, with its own channels. Dates are not
/// recorded, and the completion percentage only as a range.
/// </remarks>
public sealed class ActiveRecordingAcceptanceTests : IClassFixture<ActiveRecordingAcceptanceTests.ActiveTunerFactory>
{
    private const string Suite = "ActiveRecording";

    private static readonly string Sources = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "active-recording-sources");

    private static readonly (string Id, string Name, string Number)[] TunerChannels =
    [
        ("ar.movie", "Active Movies", "41"),
        ("ar.series", "Active Series", "42"),
    ];

    private readonly ActiveTunerFactory _factory;

    public ActiveRecordingAcceptanceTests(ActiveTunerFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ActiveRecording_MatchesRecording()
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

        var folder = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "active-recording-" + Path.GetFileName(_factory.Root));
        Directory.CreateDirectory(folder);
        var guide = Path.Combine(folder, "guide.xml");
        await File.WriteAllTextAsync(guide, XmlTv(DateTime.UtcNow), token);

        async Task<string> PostAsync(string url, string json)
        {
            using var response = await client.PostAsync(new Uri(url, UriKind.Relative), new StringContent(json, Encoding.UTF8, "application/json"), token);
            recorder.Note($"POST {url.Split('?')[0]}: {(int)response.StatusCode} {response.StatusCode}");
            return await response.Content.ReadAsStringAsync(token);
        }

        await PostAsync("/LiveTv/ListingProviders?validateListings=true", LiveTvGuide.ListingsProviderJson(guide));
        await _factory.RunTaskAsync<RefreshGuideScheduledTask>();

        var channels = JsonNode.Parse(await client.GetStringAsync($"/LiveTv/Channels?userId={user}", token))!["Items"]!.AsArray();
        string Channel(string name) => channels.First(c => c!["Name"]!.GetValue<string>() == name)!["Id"]!.GetValue<string>();
        var programs = JsonNode.Parse(await client.GetStringAsync($"/LiveTv/Programs?userId={user}", token))!["Items"]!.AsArray();
        string Program(string name, string channel) => programs.First(p => p!["Name"]!.GetValue<string>() == name && p["ChannelId"]?.GetValue<string>() == Channel(channel))!["Id"]!.GetValue<string>();

        // The film airing now, recorded without padding.
        var film = JsonNode.Parse(await client.GetStringAsync($"/LiveTv/Timers/Defaults?programId={Program("Active Film", "Active Movies")}", token))!;
        film["PrePaddingSeconds"] = 0;
        film["PostPaddingSeconds"] = 0;
        await PostAsync("/LiveTv/Timers", film.ToJsonString());

        // Two series timers, of the series channel only, with different priorities.
        foreach (var (show, priority) in new[] { ("Weekly Show", 1), ("Daily Show", 5) })
        {
            var series = JsonNode.Parse(await client.GetStringAsync($"/LiveTv/Timers/Defaults?programId={Program(show, "Active Series")}", token))!;
            series["RecordAnyChannel"] = false;
            series["RecordAnyTime"] = true;
            series["RecordNewOnly"] = false;
            series["Priority"] = priority;
            await PostAsync("/LiveTv/SeriesTimers", series.ToJsonString());
        }

        async Task<JsonArray> ListAsync(string url)
            => JsonNode.Parse(await client.GetStringAsync(url, token))!["Items"]!.AsArray();

        for (var attempt = 0; attempt < 200 && !(await ListAsync("/LiveTv/Timers")).Any(t => t!["Name"]!.GetValue<string>() == "Active Film" && t["Status"]!.GetValue<string>() == "InProgress"); attempt++)
        {
            await Task.Delay(100, token);
        }

        var timers = await ListAsync("/LiveTv/Timers");
        recorder.Note("timers: " + string.Join(", ", timers.Select(t => $"{t!["Name"]}={t["Status"]}").Order(StringComparer.Ordinal)));
        var filmTimer = timers.First(t => t!["Name"]!.GetValue<string>() == "Active Film")!["Id"]!.GetValue<string>();
        var filmTimerExternal = timers.First(t => t!["Name"]!.GetValue<string>() == "Active Film")!["ExternalId"]!.GetValue<string>();
        var seriesTimers = await ListAsync("/LiveTv/SeriesTimers");
        string SeriesTimer(string name) => seriesTimers.First(s => s!["Name"]!.GetValue<string>() == name)!["Id"]!.GetValue<string>();
        recorder.Note("series timers as created: " + string.Join(", ", seriesTimers.Select(s => $"{s!["Name"]} (priority {s["Priority"]})")));

        // The priority given on creation is not kept; set it by an update.
        foreach (var (show, priority) in new[] { ("Weekly Show", 1), ("Daily Show", 5) })
        {
            var current = JsonNode.Parse(await client.GetStringAsync($"/LiveTv/SeriesTimers/{SeriesTimer(show)}", token))!;
            current["Priority"] = priority;
            await PostAsync($"/LiveTv/SeriesTimers/{SeriesTimer(show)}", current.ToJsonString());
        }

        // The recording becomes an item once the recordings folder has been refreshed.
        JsonArray inProgress = [];
        for (var attempt = 0; attempt < 200 && inProgress.Count == 0; attempt++)
        {
            inProgress = await ListAsync($"/LiveTv/Recordings?userId={user}&isInProgress=true");
            if (inProgress.Count == 0)
            {
                await Task.Delay(100, token);
            }
        }

        string Describe(JsonNode item)
        {
            var pct = item["CompletionPercentage"]?.GetValue<double>();
            var range = pct is null ? "none" : pct > 0 && pct < 100 ? "between 0 and 100" : pct.Value.ToString(CultureInfo.InvariantCulture);
            return $"{item["Name"]}: type {item["Type"]}, status {item["Status"]?.ToString() ?? "-"}, timer is the film's {item["TimerId"]?.GetValue<string>() == filmTimer}, "
                + $"series timer {item["SeriesTimerId"]?.ToString() ?? "-"}, channel {item["ChannelName"]?.ToString() ?? "-"}, movie {item["IsMovie"]?.ToString() ?? "-"}, series {item["IsSeries"]?.ToString() ?? "-"}, "
                + $"can download {item["CanDownload"]?.ToString() ?? "-"}, run time {item["RunTimeTicks"]?.ToString() ?? "-"}, completion {range}, dates {item["StartDate"] is not null && item["EndDate"] is not null}";
        }

        // Its metadata refresh renames it (from the file's name to the NFO's title), and that
        // refresh may be queued after the ones waited for here: wait for the name, for a while.
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
        for (var attempt = 0; attempt < 100; attempt++)
        {
            inProgress = await ListAsync($"/LiveTv/Recordings?userId={user}&isInProgress=true");
            if (inProgress.All(i => i!["Name"]!.GetValue<string>() == "Active Film"))
            {
                break;
            }

            await Task.Delay(100, token);
        }

        recorder.Note("in progress: " + string.Join("; ", inProgress.Select(i => Describe(i!))));
        if (inProgress.Count > 0)
        {
            var item = JsonNode.Parse(await client.GetStringAsync($"/Items/{inProgress[0]!["Id"]}?userId={user}", token))!;
            recorder.Note("the recording on its own: " + Describe(item));
        }

        // The recording read while it is being written, by its timer's id in the service (not the
        // server's): the first part of what is there.
        using (var live = await client.GetAsync(new Uri($"/LiveTv/LiveRecordings/{filmTimerExternal}/stream", UriKind.Relative), HttpCompletionOption.ResponseHeadersRead, token))
        {
            var shown = "-";
            if (live.IsSuccessStatusCode)
            {
                await using var body = await live.Content.ReadAsStreamAsync(token);
                var buffer = new byte[256];
                var read = await body.ReadAsync(buffer, token);
                shown = "\"" + Encoding.UTF8.GetString(buffer, 0, read).Trim() + "\"";
            }

            recorder.Note($"the recording, streamed while it records: {(int)live.StatusCode} {live.Content.Headers.ContentType?.ToString() ?? "-"}, starts with {shown}");
        }

        using (var live = await client.GetAsync(new Uri("/LiveTv/LiveRecordings/no-such-recording/stream", UriKind.Relative), token))
        {
            recorder.Note($"a recording that is not recording, streamed: {(int)live.StatusCode} {live.StatusCode}");
        }

        var service = typeof(Jellyfin.LiveTv.DefaultLiveTvService).FullName!.GetMD5().ToString("N", CultureInfo.InvariantCulture);
        foreach (var (title, tuner) in new[] { ("of the server's own service", service + "_acceptance-active-tuner"), ("of a service that is not there", "0123456789abcdef0123456789abcdef_tuner") })
        {
            using var response = await client.PostAsync(new Uri($"/LiveTv/Tuners/{tuner}/Reset", UriKind.Relative), null, token);
            recorder.Note($"reset a tuner {title}: {(int)response.StatusCode} {response.StatusCode}");
        }

        foreach (var url in new[] { "/LiveTv/Channels/00000000000000000000000000000001", "/LiveTv/Recordings/00000000000000000000000000000001", "/LiveTv/Programs/00000000000000000000000000000001" })
        {
            using var response = await client.GetAsync(new Uri(url, UriKind.Relative), token);
            recorder.Note($"GET {url.Split('/')[2]} that is not there: {(int)response.StatusCode} {response.StatusCode}");
        }

        recorder.Note("not in progress: " + string.Join(", ", (await ListAsync($"/LiveTv/Recordings?userId={user}&isInProgress=false")).Select(i => i!["Name"]!.ToString()).Order(StringComparer.Ordinal)));

        async Task NoteTimersAsync(string title, string query)
        {
            var list = await ListAsync("/LiveTv/Timers?" + query);
            var names = list.GroupBy(t => $"{t!["Name"]}={t["Status"]}").Select(g => g.Count() == 1 ? g.Key : $"{g.Key} x{g.Count()}").Order(StringComparer.Ordinal);
            recorder.Note($"timers, {title}: {string.Join(", ", names)}");
        }

        await NoteTimersAsync("active", "isActive=true");
        await NoteTimersAsync("not active", "isActive=false");
        await NoteTimersAsync("scheduled", "isScheduled=true");
        await NoteTimersAsync("not scheduled", "isScheduled=false");
        await NoteTimersAsync("of the movie channel", "channelId=" + Channel("Active Movies"));
        await NoteTimersAsync("of the series channel", "channelId=" + Channel("Active Series"));
        await NoteTimersAsync("of the weekly series timer", "seriesTimerId=" + SeriesTimer("Weekly Show"));
        await NoteTimersAsync("active, of the series channel", "isActive=true&channelId=" + Channel("Active Series"));

        foreach (var (title, query) in new[] { ("default", string.Empty), ("by priority", "sortBy=Priority"), ("by priority, descending", "sortBy=Priority&sortOrder=Descending"), ("by name, descending", "sortBy=Name&sortOrder=Descending") })
        {
            var list = await ListAsync("/LiveTv/SeriesTimers?" + query);
            recorder.Note($"series timers, {title}: {string.Join(", ", list.Select(s => $"{s!["Name"]} (priority {s["Priority"]})"))}");
        }

        var weekly = SeriesTimer("Weekly Show");
        var daily = SeriesTimer("Daily Show");
        string Of(JsonNode p) => p["SeriesTimerId"]?.GetValue<string>() is { } s ? (s == weekly ? "weekly" : s == daily ? "daily" : "another") : "-";
        string ChannelName(JsonNode p) => channels.FirstOrDefault(c => c!["Id"]!.GetValue<string>() == p["ChannelId"]?.GetValue<string>())?["Name"]?.ToString() ?? "-";
        programs = await ListAsync($"/LiveTv/Programs?userId={user}");
        recorder.Note("programmes: " + string.Join("; ", programs.Select(p => $"{p!["Name"]} on {ChannelName(p!)}: timed {p["TimerId"] is not null}, status {p["Status"]?.ToString() ?? "-"}, series timer {Of(p!)}").Order(StringComparer.Ordinal)));

        using (var response = await client.DeleteAsync(new Uri($"/LiveTv/Timers/{filmTimer}", UriKind.Relative), token))
        {
            recorder.Note($"cancel the film's timer: {(int)response.StatusCode} {response.StatusCode}");
        }

        for (var attempt = 0; attempt < 200 && (await ListAsync("/LiveTv/Timers")).Any(t => t!["Status"]!.GetValue<string>() == "InProgress"); attempt++)
        {
            await Task.Delay(100, token);
        }

        await NoteTimersAsync("active, after the cancel", "isActive=true");
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
        recorder.Note("in progress, after the cancel: " + string.Join(", ", (await ListAsync($"/LiveTv/Recordings?userId={user}&isInProgress=true")).Select(i => i!["Name"]!.ToString())));

        // The recording deleted as an item: the file stays. (Its name is not recorded: a refresh
        // after the cancel may still be renaming it.)
        var recordingsList = await ListAsync($"/LiveTv/Recordings?userId={user}");
        recorder.Note($"recordings after the cancel: {recordingsList.Count}");
        foreach (var item in recordingsList)
        {
            var id = item!["Id"]!.GetValue<string>();
            using (var response = await client.DeleteAsync(new Uri($"/LiveTv/Recordings/{id}", UriKind.Relative), token))
            {
                recorder.Note($"delete the recording: {(int)response.StatusCode} {response.StatusCode}");
            }

            using (var response = await client.GetAsync(new Uri($"/LiveTv/Recordings/{id}?userId={user}", UriKind.Relative), token))
            {
                recorder.Note($"the recording afterwards: {(int)response.StatusCode} {response.StatusCode}");
            }
        }

        using (var response = await client.DeleteAsync(new Uri("/LiveTv/Recordings/00000000000000000000000000000001", UriKind.Relative), token))
        {
            recorder.Note($"delete a recording that is not there: {(int)response.StatusCode} {response.StatusCode}");
        }

        var recordings = Path.Combine(_factory.Services.GetRequiredService<MediaBrowser.Common.Configuration.IApplicationPaths>().DataPath, "livetv", "recordings");
        recorder.Note("recording files afterwards: " + (Directory.Exists(recordings) ? Directory.GetFiles(recordings, "*.ts", SearchOption.AllDirectories).Length : 0));
        recorder.Verify(Suite, "flow-active-recording");
    }

    private static string XmlTv(DateTime now)
    {
        string Time(double minutes) => now.AddMinutes(minutes).ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + " +0000";

        var xml = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<tv generator-info-name=\"acceptance\">\n");
        foreach (var (id, name, _) in TunerChannels)
        {
            xml.Append(CultureInfo.InvariantCulture, $"  <channel id=\"{id}\"><display-name lang=\"en\">{name}</display-name></channel>\n");
        }

        void Episode(string channel, double start, string show, int episode)
            => xml.Append(CultureInfo.InvariantCulture, $"  <programme start=\"{Time(start)}\" stop=\"{Time(start + 30)}\" channel=\"{channel}\"><title lang=\"en\">{show}</title><sub-title lang=\"en\">Episode {episode + 1}</sub-title><episode-num system=\"xmltv_ns\">0.{episode}.</episode-num><category lang=\"en\">Series</category></programme>\n");

        xml.Append(CultureInfo.InvariantCulture, $"  <programme start=\"{Time(-10)}\" stop=\"{Time(50)}\" channel=\"ar.movie\"><title lang=\"en\">Active Film</title><date>2010</date><category lang=\"en\">Movie</category></programme>\n");
        Episode("ar.series", 120, "Weekly Show", 0);
        Episode("ar.series", 150, "Daily Show", 0);
        Episode("ar.series", 180, "Weekly Show", 1);
        Episode("ar.series", 210, "Daily Show", 1);
        Episode("ar.movie", 240, "Weekly Show", 2);
        return xml.Append("</tv>\n").ToString();
    }

#pragma warning disable CA1034 // The suite's xUnit class fixture; nested to keep it with its only user
    /// <summary>
    /// The acceptance server with <see cref="ActiveTuner"/> added.
    /// </summary>
    public sealed class ActiveTunerFactory : AcceptanceApplicationFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services => services.AddSingleton<ITunerHost, ActiveTuner>());
        }
    }
#pragma warning restore CA1034

    /// <summary>
    /// A tuner with two channels whose streams are Matroska files.
    /// </summary>
    internal sealed class ActiveTuner : ITunerHost
    {
        public string Name => "Active Acceptance Tuner";

        public string Type => "acceptance-active";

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
                TunerHostId = "acceptance-active-tuner"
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
