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
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.LiveTv;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Series timers over a guide of future programmes, so nothing records: a series shown on a
/// standard and an HD channel and on another channel, at the usual time and at another, with a
/// repeat; timers made for it under different series timer settings (channel, time, new only,
/// days), duplicate showings of one episode, a single programme timed twice, cancelled and timed
/// again, and the series timer deleted.
/// </summary>
public sealed class SeriesTimerAcceptanceTests : IClassFixture<SeriesTimerAcceptanceTests.SeriesTunerFactory>
{
    private const string Suite = "SeriesTimers";

    private static readonly (string Id, string Name, string Number, bool IsHD)[] _channels =
    [
        ("st.sd", "Series SD", "41", false),
        ("st.hd", "Series HD", "42", true),
        ("st.alt", "Series Alt", "43", false),
    ];

    private readonly SeriesTunerFactory _factory;

    public SeriesTimerAcceptanceTests(SeriesTunerFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task SeriesTimers_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        OfflineLibraries.DisableRemoteFetchers(_factory);
        var folder = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "seriestimers-" + Path.GetFileName(_factory.Root));
        Directory.CreateDirectory(folder);

        // The guide starts at the next whole hour, at least an hour from now.
        var baseTime = DateTime.UtcNow.Date.AddHours(DateTime.UtcNow.Hour + 2);
        var guide = Path.Combine(folder, "guide.xml");
        await File.WriteAllTextAsync(guide, XmlTv(baseTime), token);
        using (var response = await client.PostAsync(new Uri("/LiveTv/ListingProviders?validateListings=true", UriKind.Relative), new StringContent(LiveTvGuide.ListingsProviderJson(guide), Encoding.UTF8, "application/json"), token))
        {
            recorder.Note($"listings: {(int)response.StatusCode}");
        }

        await _factory.RunTaskAsync<RefreshGuideScheduledTask>();
        var programs = JsonNode.Parse(await client.GetStringAsync($"/LiveTv/Programs?userId={user}&fields=ChannelInfo", token))!["Items"]!.AsArray();
        string When(JsonNode item, string field = "StartDate")
        {
            var start = DateTime.Parse(item[field]!.GetValue<string>(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);
            var hours = (start - baseTime).TotalHours;
            return $"+{hours.ToString("0", CultureInfo.InvariantCulture)}h";
        }

        string Describe(JsonNode p) => $"{p["Name"]} {(p["EpisodeTitle"] is null ? string.Empty : p["EpisodeTitle"] + " ")}on {p["ChannelName"]} at {When(p)}";
        recorder.Note("programmes: " + string.Join("; ", programs.Select(p => Describe(p!)).Order(StringComparer.Ordinal)));
        string ProgramId(string episode, string channel)
            => programs.First(p => p!["EpisodeTitle"]?.GetValue<string>() == episode && p["ChannelName"]!.GetValue<string>() == channel)!["Id"]!.GetValue<string>();

        async Task<int> PostAsync(string url, string json)
        {
            using var response = await client.PostAsync(new Uri(url, UriKind.Relative), new StringContent(json, Encoding.UTF8, "application/json"), token);
            return (int)response.StatusCode;
        }

        async Task NoteTimersAsync(string title)
        {
            var timers = JsonNode.Parse(await client.GetStringAsync("/LiveTv/Timers", token))!["Items"]!.AsArray();
            recorder.Note($"-- timers {title}");
            foreach (var line in timers.Select(t => $"{t!["Name"]} / {t["ProgramInfo"]?["EpisodeTitle"]?.ToString() ?? "-"} on {t["ChannelName"]} at {When(t!)}: {t["Status"]}{(t["SeriesTimerId"] is null ? string.Empty : " (series)")}{(t["ParentPrimaryImageTag"] is null ? string.Empty : ", with image")}").Order(StringComparer.Ordinal))
            {
                recorder.Note(line);
            }
        }

        async Task NoteSeriesTimersAsync()
        {
            var seriesTimers = JsonNode.Parse(await client.GetStringAsync("/LiveTv/SeriesTimers", token))!["Items"]!.AsArray();
            foreach (var s in seriesTimers)
            {
                recorder.Note($"series timer {s!["Name"]}: days {string.Join(",", s["Days"]!.AsArray())} ({s["DayPattern"]?.ToString() ?? "no pattern"}), any channel {s["RecordAnyChannel"]}, any time {s["RecordAnyTime"]}, new only {s["RecordNewOnly"]}, skip in library {s["SkipEpisodesInLibrary"]}, keep up to {s["KeepUpTo"]}, image {s["ParentPrimaryImageTag"] is not null}");
            }
        }

        // A series timer from the standard channel's first episode: that channel, that time,
        // new episodes only, at weekends.
        var defaults = JsonNode.Parse(await client.GetStringAsync($"/LiveTv/Timers/Defaults?programId={ProgramId("First", "Series SD")}", token))!.AsObject();
        recorder.Note($"defaults: any channel {defaults["RecordAnyChannel"]}, any time {defaults["RecordAnyTime"]}, new only {defaults["RecordNewOnly"]}, skip in library {defaults["SkipEpisodesInLibrary"]}, days {defaults["Days"]!.AsArray().Count}");
        defaults["RecordAnyChannel"] = false;
        defaults["RecordAnyTime"] = false;
        defaults["RecordNewOnly"] = true;
        defaults["KeepUpTo"] = 3;
        defaults["Days"] = new JsonArray("Saturday", "Sunday");
        recorder.Note($"series timer created: {await PostAsync("/LiveTv/SeriesTimers", defaults.ToJsonString())}");
        await NoteSeriesTimersAsync();
        await NoteTimersAsync("for one channel, one time, new only");

        var seriesTimer = JsonNode.Parse(await client.GetStringAsync("/LiveTv/SeriesTimers", token))!["Items"]![0]!.AsObject();
        var seriesTimerId = seriesTimer["Id"]!.GetValue<string>();

        async Task UpdateAsync(string title, Action<JsonObject> change)
        {
            var current = JsonNode.Parse(await client.GetStringAsync($"/LiveTv/SeriesTimers/{seriesTimerId}", token))!.AsObject();
            change(current);
            recorder.Note($"series timer updated ({title}): {await PostAsync($"/LiveTv/SeriesTimers/{seriesTimerId}", current.ToJsonString())}");
            await NoteSeriesTimersAsync();
            await NoteTimersAsync(title);
        }

        await UpdateAsync("any channel, any time, weekdays", s =>
        {
            s["RecordAnyChannel"] = true;
            s["RecordAnyTime"] = true;
            s["Days"] = new JsonArray("Monday", "Tuesday", "Wednesday", "Thursday", "Friday");
        });
        await UpdateAsync("repeats too, every day", s =>
        {
            s["RecordNewOnly"] = false;
            s["Days"] = new JsonArray("Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday");
        });
        await UpdateAsync("one odd day", s => s["Days"] = new JsonArray("Wednesday"));

        // A single programme: timed, timed again, cancelled, and timed once more.
        var single = JsonNode.Parse(await client.GetStringAsync($"/LiveTv/Timers/Defaults?programId={programs.First(p => p!["Name"]!.GetValue<string>() == "One Off")!["Id"]}", token))!;
        recorder.Note($"single timer: {await PostAsync("/LiveTv/Timers", single.ToJsonString())}");
        recorder.Note($"single timer again: {await PostAsync("/LiveTv/Timers", single.ToJsonString())}");
        var singleId = JsonNode.Parse(await client.GetStringAsync("/LiveTv/Timers", token))!["Items"]!.AsArray().First(t => t!["Name"]!.GetValue<string>() == "One Off")!["Id"]!.GetValue<string>();
        await recorder.SendAsync(HttpMethod.Get, $"/LiveTv/Timers/{singleId}");
        using (var response = await client.DeleteAsync(new Uri($"/LiveTv/Timers/{singleId}", UriKind.Relative), token))
        {
            recorder.Note($"single timer cancelled: {(int)response.StatusCode}");
        }

        await NoteTimersAsync("after cancelling the single timer");
        recorder.Note($"single timer once more: {await PostAsync("/LiveTv/Timers", single.ToJsonString())}");
        await NoteTimersAsync("after timing it once more");

        // The series timer's timers, its programme timers, and its deletion.
        var seriesTimers = JsonNode.Parse(await client.GetStringAsync($"/LiveTv/Timers?seriesTimerId={seriesTimerId}", token))!["Items"]!.AsArray();
        recorder.Note($"timers of the series timer: {seriesTimers.Count}");
        var scheduled = JsonNode.Parse(await client.GetStringAsync($"/LiveTv/Timers?isScheduled=true", token))!["Items"]!.AsArray();
        recorder.Note($"scheduled timers: {scheduled.Count}");
        using (var response = await client.DeleteAsync(new Uri($"/LiveTv/SeriesTimers/{seriesTimerId}", UriKind.Relative), token))
        {
            recorder.Note($"series timer deleted: {(int)response.StatusCode}");
        }

        using (var response = await client.GetAsync(new Uri($"/LiveTv/SeriesTimers/{seriesTimerId}", UriKind.Relative), token))
        {
            recorder.Note($"deleted series timer read: {(int)response.StatusCode}");
        }

        await NoteSeriesTimersAsync();
        await NoteTimersAsync("after deleting the series timer");

        recorder.Verify(Suite, "flow-series-timers");
    }

    private static string XmlTv(DateTime baseTime)
    {
        string Time(double hours) => baseTime.AddHours(hours).ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + " +0000";
        string Episode(string title, int number, string extra = "")
            => $"""<title lang="en">Weekly Show</title><sub-title lang="en">{title}</sub-title><category lang="en">Series</category><episode-num system="xmltv_ns">0.{number - 1}.</episode-num><icon src="http://upstream.acceptance.test/files/weekly.png" />{extra}""";

        var programmes = new (string Channel, double Start, string Body)[]
        {
            ("st.sd", 24, Episode("First", 1)),
            ("st.hd", 25, Episode("First", 1)),
            ("st.sd", 48, Episode("Second", 2)),
            ("st.sd", 72, Episode("Third", 3, """<previously-shown start="20200101000000 +0000" />""")),
            ("st.alt", 84, Episode("Fourth", 4)),
            ("st.sd", 96, Episode("Fifth", 5)),
            ("st.alt", 96, Episode("Fifth", 5)),
            ("st.alt", 30, """<title lang="en">One Off</title><category lang="en">News</category>"""),
        };

        var xml = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<tv generator-info-name=\"acceptance\">\n");
        foreach (var (id, name, _, _) in _channels)
        {
            xml.Append(CultureInfo.InvariantCulture, $"  <channel id=\"{id}\"><display-name lang=\"en\">{name}</display-name></channel>\n");
        }

        foreach (var (channel, start, body) in programmes)
        {
            xml.Append(CultureInfo.InvariantCulture, $"  <programme start=\"{Time(start)}\" stop=\"{Time(start + 1)}\" channel=\"{channel}\">{body}</programme>\n");
        }

        return xml.Append("</tv>\n").ToString();
    }

#pragma warning disable CA1034 // The suite's xUnit class fixture; nested to keep it with its only user
    /// <summary>
    /// The acceptance server with the suite's tuner.
    /// </summary>
    public sealed class SeriesTunerFactory : AcceptanceApplicationFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services => services.AddSingleton<ITunerHost, SeriesTuner>());
        }
    }
#pragma warning restore CA1034

    /// <summary>
    /// A tuner with a standard, an HD and another channel; nothing is ever streamed.
    /// </summary>
    internal sealed class SeriesTuner : ITunerHost
    {
        public string Name => "Series Tuner";

        public string Type => "acceptance-series";

        public bool IsSupported => true;

        public Task<List<ChannelInfo>> GetChannels(bool enableCache, CancellationToken cancellationToken)
            => Task.FromResult(_channels.Select(c => new ChannelInfo
            {
                Id = "seriestuner_" + c.Id,
                Name = c.Name,
                Number = c.Number,
                TunerChannelId = c.Id,
                ChannelType = ChannelType.TV,
                IsHD = c.IsHD,
                Path = UpstreamStub.FilesUrl + c.Id + ".ts",
                TunerHostId = "series-tuner"
            }).ToList());

        public Task<ILiveStream> GetChannelStream(string channelId, string streamId, IList<ILiveStream> currentLiveStreams, CancellationToken cancellationToken)
            => Task.FromException<ILiveStream>(new FileNotFoundException("The series tuner opens no streams"));

        public Task<List<MediaSourceInfo>> GetChannelStreamMediaSources(string channelId, CancellationToken cancellationToken)
            => Task.FromResult(new List<MediaSourceInfo>());

        public Task<List<TunerHostInfo>> DiscoverDevices(int discoveryDurationMs, CancellationToken cancellationToken)
            => Task.FromResult(new List<TunerHostInfo>());

        public Task Validate(TunerHostInfo info) => Task.CompletedTask;
    }
}
