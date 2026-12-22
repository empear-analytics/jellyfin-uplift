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
/// Browsing live TV as a user: programmes airing now recommended by what the user thinks of their
/// channels (a favourite, a liked, a disliked and a watched channel), programmes still to come,
/// timers that are and are not recording, and the recordings already in the recording folders
/// (a film, an episode, sports and kids programmes) filtered by kind.
/// </summary>
public sealed class LiveTvBrowsingAcceptanceTests : IClassFixture<LiveTvBrowsingAcceptanceTests.BrowsingTunerFactory>
{
    private const string Suite = "LiveTvBrowsing";

    private static readonly (string Id, string Name, string Number)[] _channels =
    [
        ("browse.fav", "Browse Favourite", "51"),
        ("browse.liked", "Browse Liked", "52"),
        ("browse.disliked", "Browse Disliked", "53"),
        ("browse.watched", "Browse Watched", "54"),
        ("browse.plain", "Browse Plain", "55"),
    ];

    private readonly BrowsingTunerFactory _factory;

    public LiveTvBrowsingAcceptanceTests(BrowsingTunerFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task LiveTvBrowsing_MatchesRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        OfflineLibraries.DisableRemoteFetchers(_factory);
        var folder = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "livetvbrowsing-" + Path.GetFileName(_factory.Root));
        var recordings = Path.Combine(folder, "recordings");
        var movies = Path.Combine(folder, "recorded-movies");
        var series = Path.Combine(folder, "recorded-series");

        // Recordings made before: a film, an episode, and sports and kids programmes.
        OfflineLibraries.Write(movies, "Old Film (2001)/Old Film (2001).ts");
        OfflineLibraries.Write(series, "Old Show/Season 1/Old Show S01E01 Pilot.ts");
        OfflineLibraries.Write(recordings, "Sports/Cup Final/Cup Final.ts");
        OfflineLibraries.Write(recordings, "Sports/Cup Final/Cup Final.nfo", "<movie><title>Cup Final</title><genre>Sports</genre></movie>");
        OfflineLibraries.Write(recordings, "Kids/Toon Time/Toon Time.ts");
        OfflineLibraries.Write(recordings, "Kids/Toon Time/Toon Time.nfo", "<movie><title>Toon Time</title><genre>Kids</genre></movie>");

        var options = JsonNode.Parse(await client.GetStringAsync("/System/Configuration/livetv", token))!.AsObject();
        options["RecordingPath"] = recordings;
        options["MovieRecordingPath"] = movies;
        options["SeriesRecordingPath"] = series;
        options["SaveRecordingNFO"] = false;
        options["SaveRecordingImages"] = false;
        using (var response = await client.PostAsync(new Uri("/System/Configuration/livetv", UriKind.Relative), new StringContent(options.ToJsonString(), Encoding.UTF8, "application/json"), token))
        {
            recorder.Note($"recording folders set: {(int)response.StatusCode}");
        }

        // Saving the options makes the libraries for the recording folders in the background; the
        // libraries can be made twice (a finding of the RecordingPaths suite), so the names are
        // shown without the number a second one gets.
        static string Unnumbered(JsonNode? name) => name!.GetValue<string>().TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9');
        string[] expected = ["Recorded Movies", "Recorded Shows", "Recordings"];
        for (var attempt = 0; attempt < 300; attempt++)
        {
            var libraries = JsonNode.Parse(await client.GetStringAsync("/Library/VirtualFolders", token))!.AsArray();
            if (libraries.Select(l => Unnumbered(l!["Name"])).Distinct().Order(StringComparer.Ordinal).SequenceEqual(expected))
            {
                break;
            }

            await Task.Delay(100, token);
        }

        await _factory.ScanLibraryAsync();

        // Programmes airing now on every channel, and one later on each.
        var now = DateTime.UtcNow;
        var guide = Path.Combine(folder, "guide.xml");
        await File.WriteAllTextAsync(guide, XmlTv(now), token);
        using (var response = await client.PostAsync(new Uri("/LiveTv/ListingProviders?validateListings=true", UriKind.Relative), new StringContent(LiveTvGuide.ListingsProviderJson(guide), Encoding.UTF8, "application/json"), token))
        {
            recorder.Note($"listings: {(int)response.StatusCode}");
        }

        await _factory.RunTaskAsync<RefreshGuideScheduledTask>();

        var channels = JsonNode.Parse(await client.GetStringAsync($"/LiveTv/Channels?userId={user}", token))!["Items"]!.AsArray();
        string Channel(string name) => channels.First(c => c!["Name"]!.GetValue<string>() == name)!["Id"]!.GetValue<string>();

        async Task<int> PostAsync(string url)
        {
            using var response = await client.PostAsync(new Uri(url, UriKind.Relative), null, token);
            return (int)response.StatusCode;
        }

        recorder.Note($"favourite channel: {await PostAsync($"/UserFavoriteItems/{Channel("Browse Favourite")}?userId={user}")}");
        recorder.Note($"liked channel: {await PostAsync($"/UserItems/{Channel("Browse Liked")}/Rating?userId={user}&likes=true")}");
        recorder.Note($"disliked channel: {await PostAsync($"/UserItems/{Channel("Browse Disliked")}/Rating?userId={user}&likes=false")}");
        recorder.Note($"watched channel: {await PostAsync($"/UserPlayedItems/{Channel("Browse Watched")}?userId={user}")}");

        async Task NoteProgramsAsync(string title, string query)
        {
            var result = JsonNode.Parse(await client.GetStringAsync($"/LiveTv/Programs/Recommended?userId={user}&{query}", token))!;
            var names = result["Items"]!.AsArray().Select(p => $"{p!["Name"]}");
            recorder.Note($"{title}: {string.Join(", ", names)} (of {result["TotalRecordCount"]})");
        }

        await NoteProgramsAsync("recommended airing", "isAiring=true");
        await NoteProgramsAsync("recommended airing, two", "isAiring=true&limit=2");
        await NoteProgramsAsync("recommended airing series", "isAiring=true&isSeries=true");
        await NoteProgramsAsync("recommended airing news", "isAiring=true&isNews=true");
        await NoteProgramsAsync("recommended to come", "isAiring=false&hasAired=false");
        await NoteProgramsAsync("recommended to come, kids", "hasAired=false&isKids=true");

        // A timer for a programme still to come; none is recording.
        var later = JsonNode.Parse(await client.GetStringAsync($"/LiveTv/Programs?userId={user}&hasAired=false&isAiring=false&searchTerm=Later", token))!["Items"]!.AsArray().First()!;
        var defaults = JsonNode.Parse(await client.GetStringAsync($"/LiveTv/Timers/Defaults?programId={later["Id"]}", token))!;
        using (var response = await client.PostAsync(new Uri("/LiveTv/Timers", UriKind.Relative), new StringContent(defaults.ToJsonString(), Encoding.UTF8, "application/json"), token))
        {
            recorder.Note($"timer for {later["Name"]}: {(int)response.StatusCode}");
        }

        foreach (var active in new[] { "true", "false" })
        {
            var timers = JsonNode.Parse(await client.GetStringAsync($"/LiveTv/Timers?isActive={active}", token))!["Items"]!.AsArray();
            recorder.Note($"timers recording {active}: {string.Join(", ", timers.Select(t => t!["Name"]))}");
        }

        // The recordings in the recording folders, by kind.
        async Task NoteRecordingsAsync(string title, string query)
        {
            var result = JsonNode.Parse(await client.GetStringAsync($"/LiveTv/Recordings?userId={user}{query}", token))!;
            var names = result["Items"]!.AsArray().Select(r => $"{r!["Name"]}/{r["Type"]}").Order(StringComparer.Ordinal);
            recorder.Note($"recordings {title}: {string.Join(", ", names)} (of {result["TotalRecordCount"]})");
        }

        var folders = JsonNode.Parse(await client.GetStringAsync($"/LiveTv/Recordings/Folders?userId={user}", token))!["Items"]!.AsArray();
        recorder.Note("recording folders: " + string.Join(", ", folders.Select(f => $"{Unnumbered(f!["Name"])}/{f["CollectionType"]?.ToString() ?? "-"}").Distinct().Order(StringComparer.Ordinal)));
        await NoteRecordingsAsync("all", string.Empty);
        await NoteRecordingsAsync("movies", "&isMovie=true");
        await NoteRecordingsAsync("not movies", "&isMovie=false");
        await NoteRecordingsAsync("series", "&isSeries=true");
        await NoteRecordingsAsync("not series", "&isSeries=false");
        await NoteRecordingsAsync("sports", "&isSports=true");
        await NoteRecordingsAsync("kids", "&isKids=true");
        await NoteRecordingsAsync("in progress", "&isInProgress=true");
        await NoteRecordingsAsync("first two", "&startIndex=0&limit=2&enableTotalRecordCount=true");

        recorder.Verify(Suite, "flow-live-tv-browsing");
    }

    private static string XmlTv(DateTime now)
    {
        string Time(DateTime t) => t.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + " +0000";
        var start = now.AddSeconds(-60);
        var end = now.AddHours(2);
        var programmes = new (string Channel, string Body)[]
        {
            ("browse.fav", """<title lang="en">Favourite Hour</title><category lang="en">Talk</category><live />"""),
            ("browse.liked", """<title lang="en">Liked Hour</title><sub-title lang="en">Fresh</sub-title><category lang="en">Series</category><episode-num system="xmltv_ns">0.0.</episode-num>"""),
            ("browse.disliked", """<title lang="en">Disliked Hour</title><category lang="en">News</category>"""),
            ("browse.watched", """<title lang="en">Watched Hour</title><category lang="en">Talk</category>"""),
            ("browse.plain", """<title lang="en">Plain Hour</title><category lang="en">Talk</category>"""),
        };

        var xml = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<tv generator-info-name=\"acceptance\">\n");
        foreach (var (id, name, _) in _channels)
        {
            xml.Append(CultureInfo.InvariantCulture, $"  <channel id=\"{id}\"><display-name lang=\"en\">{name}</display-name></channel>\n");
        }

        foreach (var (channel, body) in programmes)
        {
            xml.Append(CultureInfo.InvariantCulture, $"  <programme start=\"{Time(start)}\" stop=\"{Time(end)}\" channel=\"{channel}\">{body}</programme>\n");
        }

        xml.Append(CultureInfo.InvariantCulture, $"  <programme start=\"{Time(end)}\" stop=\"{Time(end.AddHours(1))}\" channel=\"browse.plain\"><title lang=\"en\">Later Kids</title><category lang=\"en\">Kids</category></programme>\n");
        xml.Append(CultureInfo.InvariantCulture, $"  <programme start=\"{Time(end)}\" stop=\"{Time(end.AddHours(1))}\" channel=\"browse.fav\"><title lang=\"en\">Later Talk</title><category lang=\"en\">Talk</category></programme>\n");
        return xml.Append("</tv>\n").ToString();
    }

#pragma warning disable CA1034 // The suite's xUnit class fixture; nested to keep it with its only user
    /// <summary>
    /// The acceptance server with the suite's tuner.
    /// </summary>
    public sealed class BrowsingTunerFactory : AcceptanceApplicationFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services => services.AddSingleton<ITunerHost, BrowsingTuner>());
        }
    }
#pragma warning restore CA1034

    /// <summary>
    /// A tuner with the suite's channels; nothing is ever streamed.
    /// </summary>
    internal sealed class BrowsingTuner : ITunerHost
    {
        public string Name => "Browsing Tuner";

        public string Type => "acceptance-browsing";

        public bool IsSupported => true;

        public Task<List<ChannelInfo>> GetChannels(bool enableCache, CancellationToken cancellationToken)
            => Task.FromResult(_channels.Select(c => new ChannelInfo
            {
                Id = "browsingtuner_" + c.Id,
                Name = c.Name,
                Number = c.Number,
                TunerChannelId = c.Id,
                ChannelType = ChannelType.TV,
                Path = UpstreamStub.FilesUrl + c.Id + ".ts",
                TunerHostId = "browsing-tuner"
            }).ToList());

        public Task<ILiveStream> GetChannelStream(string channelId, string streamId, IList<ILiveStream> currentLiveStreams, CancellationToken cancellationToken)
            => Task.FromException<ILiveStream>(new FileNotFoundException("The browsing tuner opens no streams"));

        public Task<List<MediaSourceInfo>> GetChannelStreamMediaSources(string channelId, CancellationToken cancellationToken)
            => Task.FromResult(new List<MediaSourceInfo>());

        public Task<List<TunerHostInfo>> DiscoverDevices(int discoveryDurationMs, CancellationToken cancellationToken)
            => Task.FromResult(new List<TunerHostInfo>());

        public Task Validate(TunerHostInfo info) => Task.CompletedTask;
    }
}
