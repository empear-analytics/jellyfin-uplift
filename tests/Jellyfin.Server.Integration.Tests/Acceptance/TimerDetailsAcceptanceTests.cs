using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Jellyfin.LiveTv.Guide;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Timers of a series that is also in a show library, with a poster, a thumb and a backdrop, and of
/// a series that is not: which images the programmes, the timers and the series timers borrow, and
/// from what. Then a timer made from the channel and programme alone, a timer and a series timer
/// updated with only the server's ids (no ids of the guide), and timers for things that are not
/// there.
/// </summary>
public sealed class TimerDetailsAcceptanceTests : IClassFixture<SeriesTimerAcceptanceTests.SeriesTunerFactory>
{
    private const string Suite = "TimerDetails";

    // A 1x1 PNG.
    private static readonly byte[] _png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    private readonly SeriesTimerAcceptanceTests.SeriesTunerFactory _factory;

    public TimerDetailsAcceptanceTests(SeriesTimerAcceptanceTests.SeriesTunerFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task TimerDetails_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        OfflineLibraries.DisableRemoteFetchers(_factory);
        var folder = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "timerdetails-" + Path.GetFileName(_factory.Root));
        OfflineLibraries.Write(folder, "shows/Kept Show/Season 01/Kept Show S01E01.mkv");
        OfflineLibraries.Write(folder, "shows/Kept Show/poster.png", _png);
        OfflineLibraries.Write(folder, "shows/Kept Show/landscape.png", _png);
        OfflineLibraries.Write(folder, "shows/Kept Show/backdrop.png", _png);
        await OfflineLibraries.AddAsync(_factory, client, "Kept Shows", "tvshows", Path.Combine(folder, "shows"));
        await _factory.ScanLibraryAsync();
        var series = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Series&fields=Path", token))!["Items"]!.AsArray()
            .First(s => s!["Name"]!.GetValue<string>() == "Kept Show")!;
        var seriesId = series["Id"]!.GetValue<string>();
        recorder.Note($"library series: {series["Name"]}, images {string.Join(", ", series["ImageTags"]!.AsObject().Select(p => p.Key).Order(StringComparer.Ordinal))}, backdrops {series["BackdropImageTags"]!.AsArray().Count}");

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
        string ProgramId(string name, string episode)
            => programs.First(p => p!["Name"]!.GetValue<string>() == name && p["EpisodeTitle"]?.GetValue<string>() == episode)!["Id"]!.GetValue<string>();
        var programIds = programs.Select(p => p!["Id"]!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);

        string Source(JsonNode? id)
        {
            var value = id?.GetValue<string>();
            return value switch
            {
                null => "none",
                _ when string.Equals(value, seriesId, StringComparison.OrdinalIgnoreCase) => "the library series",
                _ when programIds.Contains(value) => "a programme",
                _ => "something else",
            };
        }

        string Images(JsonNode dto)
            => $"primary from {Source(dto["ParentPrimaryImageItemId"])}, thumb from {Source(dto["ParentThumbItemId"])}, backdrop from {Source(dto["ParentBackdropItemId"])}";
        string When(JsonNode item)
        {
            var start = DateTime.Parse(item["StartDate"]!.GetValue<string>(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);
            return "+" + (start - baseTime).TotalHours.ToString("0", CultureInfo.InvariantCulture) + "h";
        }

        recorder.Note("-- programmes");
        foreach (var program in JsonNode.Parse(await client.GetStringAsync($"/LiveTv/Programs?userId={user}&fields=ChannelInfo", token))!["Items"]!.AsArray().OrderBy(p => p!["Name"]!.GetValue<string>(), StringComparer.Ordinal).ThenBy(p => When(p!), StringComparer.Ordinal))
        {
            recorder.Note($"{program!["Name"]} / {program["EpisodeTitle"]} at {When(program)}: {Images(program)}");
        }

        async Task<int> PostAsync(string url, string json)
        {
            using var response = await client.PostAsync(new Uri(url, UriKind.Relative), new StringContent(json, Encoding.UTF8, "application/json"), token);
            return (int)response.StatusCode;
        }

        async Task NoteAsync(string title)
        {
            recorder.Note("-- " + title);
            foreach (var timer in JsonNode.Parse(await client.GetStringAsync("/LiveTv/Timers", token))!["Items"]!.AsArray().OrderBy(t => t!["Name"]!.GetValue<string>(), StringComparer.Ordinal).ThenBy(t => When(t!), StringComparer.Ordinal))
            {
                recorder.Note($"timer {timer!["Name"]} at {When(timer)}: padding {timer["PrePaddingSeconds"]}/{timer["PostPaddingSeconds"]}, priority {timer["Priority"]}, {(timer["SeriesTimerId"] is null ? "single" : "of a series timer")}, {Images(timer)}");
            }

            foreach (var seriesTimer in JsonNode.Parse(await client.GetStringAsync("/LiveTv/SeriesTimers", token))!["Items"]!.AsArray().OrderBy(t => t!["Name"]!.GetValue<string>(), StringComparer.Ordinal))
            {
                recorder.Note($"series timer {seriesTimer!["Name"]}: padding {seriesTimer["PrePaddingSeconds"]}/{seriesTimer["PostPaddingSeconds"]}, priority {seriesTimer["Priority"]}, keep up to {seriesTimer["KeepUpTo"]}, {Images(seriesTimer)}");
            }
        }

        // Series timers for the series in the library and for the one that is not.
        foreach (var name in new[] { "Kept Show", "Guide Show" })
        {
            var defaults = JsonNode.Parse(await client.GetStringAsync($"/LiveTv/Timers/Defaults?programId={ProgramId(name, "First")}", token))!;
            recorder.Note($"series timer for {name}: {await PostAsync("/LiveTv/SeriesTimers", defaults.ToJsonString())}");
        }

        await NoteAsync("after the series timers");

        // A timer from the channel and the programme alone: the server fills in the guide's ids.
        var lone = programs.First(p => p!["Name"]!.GetValue<string>() == "Lone Film")!;
        var bare = new JsonObject
        {
            ["ChannelId"] = lone["ChannelId"]!.GetValue<string>(),
            ["ProgramId"] = lone["Id"]!.GetValue<string>(),
            ["Name"] = "Lone Film",
            ["StartDate"] = lone["StartDate"]!.GetValue<string>(),
            ["EndDate"] = lone["EndDate"]!.GetValue<string>(),
        };
        recorder.Note($"timer from the channel and programme alone: {await PostAsync("/LiveTv/Timers", bare.ToJsonString())}");
        var serviceName = JsonNode.Parse(await client.GetStringAsync($"/LiveTv/Timers/Defaults?programId={lone["Id"]}", token))!["ServiceName"]!.GetValue<string>();
        bare["ServiceName"] = serviceName;
        recorder.Note($"timer from the channel, programme and service name: {await PostAsync("/LiveTv/Timers", bare.ToJsonString())}");

        await NoteAsync("after the bare timer");

        static JsonObject WithoutGuideIds(JsonNode dto)
        {
            var copy = dto.DeepClone().AsObject();
            foreach (var key in copy.Select(p => p.Key).Where(k => k.StartsWith("External", StringComparison.Ordinal)).ToList())
            {
                copy.Remove(key);
            }

            return copy;
        }

        // Updates that carry only the server's ids.
        var timers = JsonNode.Parse(await client.GetStringAsync("/LiveTv/Timers", token))!["Items"]!.AsArray();
        var keptTimer = timers.First(t => t!["Name"]!.GetValue<string>() == "Kept Show" && t["SeriesTimerId"] is not null)!;
        var keptChange = WithoutGuideIds(keptTimer);
        keptChange["PrePaddingSeconds"] = 120;
        keptChange["PostPaddingSeconds"] = 300;
        recorder.Note($"Kept Show timer updated with server ids: {await PostAsync($"/LiveTv/Timers/{keptTimer["Id"]}", keptChange.ToJsonString())}");
        var loneTimer = timers.First(t => t!["Name"]!.GetValue<string>() == "Lone Film")!;
        var loneChange = WithoutGuideIds(loneTimer);
        loneChange["Priority"] = 5;
        recorder.Note($"Lone Film timer updated with server ids: {await PostAsync($"/LiveTv/Timers/{loneTimer["Id"]}", loneChange.ToJsonString())}");
        var keptSeries = JsonNode.Parse(await client.GetStringAsync("/LiveTv/SeriesTimers", token))!["Items"]!.AsArray().First(s => s!["Name"]!.GetValue<string>() == "Kept Show")!;
        var seriesChange = WithoutGuideIds(keptSeries);
        seriesChange["Priority"] = 7;
        seriesChange["KeepUpTo"] = 2;
        seriesChange["PrePaddingSeconds"] = 60;
        recorder.Note($"Kept Show series timer updated with server ids: {await PostAsync($"/LiveTv/SeriesTimers/{keptSeries["Id"]}", seriesChange.ToJsonString())}");
        await NoteAsync("after the updates");

        recorder.Note("-- things that are not there");
        const string Unknown = "0badc0de000040008000000000000001";
        recorder.Note($"timer for an unknown programme: {await PostAsync("/LiveTv/Timers", new JsonObject { ["ChannelId"] = lone["ChannelId"]!.GetValue<string>(), ["ProgramId"] = Unknown, ["Name"] = "Nothing", ["StartDate"] = lone["StartDate"]!.GetValue<string>(), ["EndDate"] = lone["EndDate"]!.GetValue<string>() }.ToJsonString())}");
        recorder.Note($"unknown timer updated: {await PostAsync($"/LiveTv/Timers/{Unknown}", loneChange.ToJsonString())}");
        recorder.Note($"unknown series timer updated: {await PostAsync($"/LiveTv/SeriesTimers/{Unknown}", seriesChange.ToJsonString())}");
        using (var response = await client.GetAsync(new Uri($"/LiveTv/Timers/Defaults?programId={Unknown}", UriKind.Relative), token))
        {
            recorder.Note($"defaults for an unknown programme: {(int)response.StatusCode}");
        }

        await NoteAsync("at the end");
        recorder.Verify(Suite, "flow-timer-details");
    }

    private static string XmlTv(DateTime baseTime)
    {
        string Time(double hours) => baseTime.AddHours(hours).ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + " +0000";
        static string Episode(string series, string title, int number)
            => $"""<title lang="en">{series}</title><sub-title lang="en">{title}</sub-title><category lang="en">Series</category><episode-num system="xmltv_ns">0.{number - 1}.</episode-num><icon src="http://upstream.acceptance.test/files/{series.Replace(' ', '-')}.png" />""";

        var programmes = new (string Channel, double Start, string Body)[]
        {
            ("st.sd", 24, Episode("Kept Show", "First", 1)),
            ("st.sd", 48, Episode("Kept Show", "Second", 2)),
            ("st.hd", 30, Episode("Guide Show", "First", 1)),
            ("st.hd", 54, Episode("Guide Show", "Second", 2)),
            ("st.alt", 36, """<title lang="en">Lone Film</title><category lang="en">Movie</category>"""),
        };

        var xml = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<tv generator-info-name=\"acceptance\">\n");
        foreach (var (id, name) in new[] { ("st.sd", "Series SD"), ("st.hd", "Series HD"), ("st.alt", "Series Alt") })
        {
            xml.Append(CultureInfo.InvariantCulture, $"  <channel id=\"{id}\"><display-name lang=\"en\">{name}</display-name></channel>\n");
        }

        foreach (var (channel, start, body) in programmes)
        {
            xml.Append(CultureInfo.InvariantCulture, $"  <programme start=\"{Time(start)}\" stop=\"{Time(start + 1)}\" channel=\"{channel}\">{body}</programme>\n");
        }

        return xml.Append("</tv>\n").ToString();
    }
}
