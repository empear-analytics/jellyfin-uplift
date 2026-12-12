using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Jellyfin.LiveTv.Guide;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Acceptance tests for live TV over HTTP: channels, the guide's programmes, recommendations,
/// recordings, timers and series timers, on the offline setup of <see cref="LiveTvGuide"/>.
/// </summary>
/// <remarks>
/// These protect the refactoring campaign (docs/refactoring/), whose LiveTv lane had no test
/// over HTTP. Programme dates change from day to day and are masked; ids are numbered. Set
/// JELLYFIN_ACCEPTANCE_RECORD=1 to (re)record.
/// </remarks>
[TestCaseOrderer(typeof(OrdinalTestCaseOrderer))]
public sealed class LiveTvAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "LiveTv";

    private static readonly Dictionary<string, Func<LiveTvGuide, string>> _cases = new(StringComparer.Ordinal)
    {
        ["info"] = _ => "/LiveTv/Info",
        ["guide-info"] = _ => "/LiveTv/GuideInfo",
        ["tuner-host-types"] = _ => "/LiveTv/TunerHosts/Types",
        ["listing-provider-default"] = _ => "/LiveTv/ListingProviders/Default",
        ["listing-provider-lineups"] = g => $"/LiveTv/ListingProviders/Lineups?id={g.ListingsProviderId}&type=xmltv",
        ["channel-mapping-options"] = g => $"/LiveTv/ChannelMappingOptions?providerId={g.ListingsProviderId}",
        ["channels"] = g => $"/LiveTv/Channels?userId={g.UserId}",
        ["channels-tv"] = g => $"/LiveTv/Channels?userId={g.UserId}&type=TV",
        ["channels-radio"] = g => $"/LiveTv/Channels?userId={g.UserId}&type=Radio",
        ["channels-sorted-paged"] = g => $"/LiveTv/Channels?userId={g.UserId}&sortBy=SortName&sortOrder=Descending&startIndex=1&limit=2",
        ["channels-with-programs"] = g => $"/LiveTv/Channels?userId={g.UserId}&addCurrentProgram=true&enableUserData=true&fields=Overview,ChannelInfo",
        ["channels-favorites"] = g => $"/LiveTv/Channels?userId={g.UserId}&isFavorite=true",
        ["channels-kids"] = g => $"/LiveTv/Channels?userId={g.UserId}&isKids=true&enableImages=false",
        ["channels-no-user"] = _ => "/LiveTv/Channels?enableFavoriteSorting=true",
        ["channel"] = g => $"/LiveTv/Channels/{g.Channels["Acceptance News"]}?userId={g.UserId}",
        ["channel-radio"] = g => $"/LiveTv/Channels/{g.Channels["Acceptance Radio"]}",
        ["channel-unknown"] = _ => $"/LiveTv/Channels/{Guid.Empty}",
        ["programs"] = g => $"/LiveTv/Programs?userId={g.UserId}&sortBy=StartDate,SortName",
        ["programs-of-channel"] = g => $"/LiveTv/Programs?userId={g.UserId}&channelIds={g.Channels["Acceptance Movies"]}",
        ["programs-movies"] = g => $"/LiveTv/Programs?userId={g.UserId}&isMovie=true&sortBy=SortName",
        ["programs-series"] = g => $"/LiveTv/Programs?userId={g.UserId}&isSeries=true&sortBy=StartDate,SortName",
        ["programs-kids"] = g => $"/LiveTv/Programs?userId={g.UserId}&isKids=true",
        ["programs-news"] = g => $"/LiveTv/Programs?userId={g.UserId}&isNews=true&sortBy=StartDate",
        ["programs-sports"] = g => $"/LiveTv/Programs?userId={g.UserId}&isSports=true",
        ["programs-airing"] = g => $"/LiveTv/Programs?userId={g.UserId}&isAiring=true",
        ["programs-not-aired"] = g => $"/LiveTv/Programs?userId={g.UserId}&hasAired=false&sortBy=StartDate,SortName&limit=3",
        ["programs-genres"] = g => $"/LiveTv/Programs?userId={g.UserId}&genres=Drama",
        ["programs-fields"] = g => $"/LiveTv/Programs?userId={g.UserId}&fields=Overview,Genres,People,ChannelInfo&enableImages=false&sortBy=SortName,StartDate&startIndex=2&limit=3",
        ["programs-date-window"] = g => $"/LiveTv/Programs?userId={g.UserId}&minStartDate=2000-01-01T00:00:00Z&maxStartDate=2000-01-02T00:00:00Z",
        ["programs-series-timer"] = g => $"/LiveTv/Programs?userId={g.UserId}&seriesTimerId=nosuch",
        ["programs-recommended"] = g => $"/LiveTv/Programs/Recommended?userId={g.UserId}&limit=4",
        ["programs-recommended-airing"] = g => $"/LiveTv/Programs/Recommended?userId={g.UserId}&isAiring=true",
        ["programs-recommended-movies"] = g => $"/LiveTv/Programs/Recommended?userId={g.UserId}&isMovie=true&hasAired=false&fields=Overview",
        ["program"] = g => $"/LiveTv/Programs/{g.Programs["The Acceptance Movie"]}?userId={g.UserId}",
        ["program-episode"] = g => $"/LiveTv/Programs/{g.Programs["Acceptance Report"]}",
        ["program-unknown"] = _ => $"/LiveTv/Programs/{Guid.Empty}",
        ["recordings"] = g => $"/LiveTv/Recordings?userId={g.UserId}",
        ["recordings-in-progress"] = g => $"/LiveTv/Recordings?userId={g.UserId}&isInProgress=true&fields=Overview",
        ["recordings-series"] = g => $"/LiveTv/Recordings/Series?userId={g.UserId}",
        ["recordings-groups"] = g => $"/LiveTv/Recordings/Groups?userId={g.UserId}",
        ["recordings-folders"] = g => $"/LiveTv/Recordings/Folders?userId={g.UserId}",
        ["recording-unknown"] = _ => $"/LiveTv/Recordings/{Guid.Empty}",
        ["timers"] = _ => "/LiveTv/Timers",
        ["timer-unknown"] = _ => "/LiveTv/Timers/nosuch",
        ["timer-defaults"] = g => $"/LiveTv/Timers/Defaults?programId={g.Programs["The Acceptance Movie"]}",
        ["timer-defaults-no-program"] = _ => "/LiveTv/Timers/Defaults",
        ["series-timers"] = _ => "/LiveTv/SeriesTimers",
        ["series-timer-unknown"] = _ => "/LiveTv/SeriesTimers/nosuch",
    };

    private readonly AcceptanceApplicationFactory _factory;

    public LiveTvAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    public static TheoryData<string> CaseIds => new(_cases.Keys.Order(StringComparer.Ordinal));

    [Theory]
    [MemberData(nameof(CaseIds))]
    public async Task Get_MatchesRecording(string caseId)
    {
        var (guide, recorder) = await StartAsync();

        await recorder.SendAsync(HttpMethod.Get, _cases[caseId](guide));

        recorder.Verify(Suite, caseId);
    }

    [Fact]
    public async Task PostPrograms_MatchesRecording()
    {
        var (guide, recorder) = await StartAsync();

        await recorder.SendAsync(
            HttpMethod.Post,
            "/LiveTv/Programs",
            $$"""{"UserId":"{{guide.UserId}}","ChannelIds":["{{guide.Channels["Acceptance Kids"]}}","{{guide.Channels["Acceptance Radio"]}}"],"SortBy":["StartDate"],"SortOrder":"Descending","Fields":["Overview"],"EnableTotalRecordCount":true}""");
        await recorder.SendAsync(HttpMethod.Post, "/LiveTv/Programs", """{"IsMovie":true,"Limit":1,"EnableImages":false}""");
        await recorder.SendAsync(HttpMethod.Post, "/LiveTv/Programs", """{"Genres":["Action"],"GenreIds":[],"IsSeries":false}""");

        recorder.Verify(Suite, "flow-post-programs");
    }

    [Fact]
    public async Task TimerLifecycle_MatchesRecording()
    {
        var (guide, recorder) = await StartAsync();
        var program = guide.Programs["Sequel of Acceptance"];

        var defaults = await recorder.SendAsync(HttpMethod.Get, $"/LiveTv/Timers/Defaults?programId={program}");
        await recorder.SendAsync(HttpMethod.Post, "/LiveTv/Timers", defaults);
        var timers = await recorder.SendAsync(HttpMethod.Get, "/LiveTv/Timers?isActive=false&isScheduled=true");
        var timer = FirstItemId(timers);
        var timerJson = await recorder.SendAsync(HttpMethod.Get, $"/LiveTv/Timers/{timer}");
        await recorder.SendAsync(HttpMethod.Post, $"/LiveTv/Timers/{timer}", With(timerJson, ("PrePaddingSeconds", 120), ("PostPaddingSeconds", 300)));
        await recorder.SendAsync(HttpMethod.Get, $"/LiveTv/Timers/{timer}");
        await recorder.SendAsync(HttpMethod.Get, $"/LiveTv/Programs/{program}?userId={guide.UserId}");
        await recorder.SendAsync(HttpMethod.Get, $"/LiveTv/Timers?channelId={guide.Channels["Acceptance Movies"]}");
        await recorder.SendAsync(HttpMethod.Get, $"/LiveTv/Timers?channelId={guide.Channels["Acceptance News"]}");
        await recorder.SendAsync(HttpMethod.Delete, $"/LiveTv/Timers/{timer}");
        await recorder.SendAsync(HttpMethod.Get, "/LiveTv/Timers");
        await recorder.SendAsync(HttpMethod.Delete, "/LiveTv/Timers/nosuch");

        recorder.Verify(Suite, "flow-timer-lifecycle");
    }

    [Fact]
    public async Task SeriesTimerLifecycle_MatchesRecording()
    {
        var (guide, recorder) = await StartAsync();
        var program = guide.Programs["Acceptance Report"];

        var defaults = await recorder.SendAsync(HttpMethod.Get, $"/LiveTv/Timers/Defaults?programId={program}");
        await recorder.SendAsync(HttpMethod.Post, "/LiveTv/SeriesTimers", With(defaults, ("RecordAnyChannel", false), ("RecordNewOnly", false), ("KeepUpTo", 3)));
        var seriesTimers = await recorder.SendAsync(HttpMethod.Get, "/LiveTv/SeriesTimers?sortBy=Priority&sortOrder=Descending");
        var seriesTimer = FirstItemId(seriesTimers);
        var seriesTimerJson = await recorder.SendAsync(HttpMethod.Get, $"/LiveTv/SeriesTimers/{seriesTimer}");
        await recorder.SendAsync(HttpMethod.Get, $"/LiveTv/Timers?seriesTimerId={seriesTimer}");
        await recorder.SendAsync(HttpMethod.Get, $"/LiveTv/Programs?userId={guide.UserId}&seriesTimerId={seriesTimer}");
        await recorder.SendAsync(HttpMethod.Post, $"/LiveTv/SeriesTimers/{seriesTimer}", With(seriesTimerJson, ("RecordNewOnly", true), ("KeepUpTo", 1)));
        await recorder.SendAsync(HttpMethod.Get, $"/LiveTv/SeriesTimers/{seriesTimer}");
        await recorder.SendAsync(HttpMethod.Get, $"/LiveTv/Timers?seriesTimerId={seriesTimer}");
        await recorder.SendAsync(HttpMethod.Delete, $"/LiveTv/SeriesTimers/{seriesTimer}");
        await recorder.SendAsync(HttpMethod.Get, "/LiveTv/SeriesTimers");
        await recorder.SendAsync(HttpMethod.Get, "/LiveTv/Timers");

        recorder.Verify(Suite, "flow-series-timer-lifecycle");
    }

    private static string FirstItemId(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.GetProperty("Items")[0].GetProperty("Id").GetString() ?? string.Empty;
    }

    private static string With(string json, params (string Name, object Value)[] changes)
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(json)!.AsObject();
        foreach (var (name, value) in changes)
        {
            node[name] = System.Text.Json.Nodes.JsonValue.Create(value);
        }

        return node.ToJsonString();
    }

    private async Task<(LiveTvGuide Guide, HttpRecorder Recorder)> StartAsync()
    {
        var guide = await LiveTvGuide.GetAsync(_factory);
        var client = await _factory.CreateAuthenticatedClientAsync();
        return (guide, new HttpRecorder(_factory, client));
    }
}
