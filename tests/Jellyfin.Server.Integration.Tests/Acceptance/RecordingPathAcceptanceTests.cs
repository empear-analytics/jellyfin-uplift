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
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.LiveTv;
using MediaBrowser.Model.MediaInfo;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Where recordings are written: with recording subfolders on, NFO files saved, and folders of their
/// own for movies and series, programmes for kids, sports, news, a film with a year, an episode, and one
/// with no category are recorded until they end; the files and the libraries made for the
/// recording folders are listed, and the folders of their own are given up again.
/// </summary>
public sealed class RecordingPathAcceptanceTests : IClassFixture<RecordingPathAcceptanceTests.PathTunerFactory>
{
    private const string Suite = "RecordingPaths";

    private static readonly (string Id, string Name, string Number, string Programme)[] _channels =
    [
        ("path.kids", "Path Kids", "31", """<title lang="en">Cartoon Hour</title><desc lang="en">Drawn &lt;b&gt;fun&lt;/b&gt; with &quot;quotes&quot;.</desc><category lang="en">Kids</category><rating system="VCHIP"><value>TV-Y</value></rating>"""),
        ("path.sports", "Path Sports", "32", """<title lang="en">Match Day</title><category lang="en">Sports</category><star-rating><value>8/10</value></star-rating>"""),
        ("path.news", "Path News", "33", """<title lang="en">Evening News</title><category lang="en">News</category>"""),
        ("path.movie", "Path Movie", "34", """<title lang="en">Path Film</title><desc lang="en">A film about paths.</desc><credits><director>Dee Rector</director><writer>Wren Writer</writer><actor role="Walker">Ann Actor</actor></credits><date>20040315</date><category lang="en">Movie</category><category lang="en">Drama</category><rating system="MPAA"><value>PG-13</value></rating><star-rating><value>7.5/10</value></star-rating>"""),
        ("path.series", "Path Series", "35", """<title lang="en">Path Show</title><sub-title lang="en">Second Step</sub-title><desc lang="en">The second step.</desc><category lang="en">Series</category><category lang="en">Comedy</category><episode-num system="xmltv_ns">1.1.</episode-num><episode-num system="dd_progid">EP00000001.0002</episode-num><rating system="VCHIP"><value>TV-PG</value></rating><previously-shown start="20200101000000 +0000" />"""),
        ("path.other", "Path Other", "36", """<title lang="en">Plain Programme</title>"""),
    ];

    private readonly PathTunerFactory _factory;

    public RecordingPathAcceptanceTests(PathTunerFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task RecordingPaths_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        OfflineLibraries.DisableRemoteFetchers(_factory);
        foreach (var (id, _, _, _) in _channels)
        {
            UpstreamStub.Files[id + ".ts"] = (Encoding.ASCII.GetBytes($"G transport stream of {id} "), "video/mp2t");
        }

        var folder = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "recordingpaths-" + Path.GetFileName(_factory.Root));
        var recordings = Path.Combine(folder, "recordings");
        var movies = Path.Combine(folder, "recorded-movies");
        var series = Path.Combine(folder, "recorded-series");
        Directory.CreateDirectory(folder);

        async Task SetOptionsAsync(string title, Action<JsonObject> change)
        {
            var options = JsonNode.Parse(await client.GetStringAsync("/System/Configuration/livetv", token))!.AsObject();
            change(options);
            using var response = await client.PostAsync(new Uri("/System/Configuration/livetv", UriKind.Relative), new StringContent(options.ToJsonString(), Encoding.UTF8, "application/json"), token);
            recorder.Note($"{title}: {(int)response.StatusCode}");
        }

        await SetOptionsAsync("recording folders set", o =>
        {
            o["RecordingPath"] = recordings;
            o["MovieRecordingPath"] = movies;
            o["SeriesRecordingPath"] = series;
            o["EnableRecordingSubfolders"] = true;
            o["SaveRecordingNFO"] = true;
            o["SaveRecordingImages"] = false;
        });

        // Library changes are applied in the background, so the libraries are waited for by name.
        async Task NoteLibrariesAsync(string title, params string[] expected)
        {
            JsonArray libraries = [];
            for (var attempt = 0; attempt < 300; attempt++)
            {
                libraries = JsonNode.Parse(await client.GetStringAsync("/Library/VirtualFolders", token))!.AsArray();
                if (libraries.Select(l => l!["Name"]!.GetValue<string>()).Order(StringComparer.Ordinal).SequenceEqual(expected))
                {
                    break;
                }

                await Task.Delay(100, token);
            }

            recorder.Note($"libraries {title}: " + string.Join(", ", libraries.Select(l => $"{l!["Name"]}/{l["CollectionType"]?.ToString() ?? "-"} at {string.Join("+", l["Locations"]!.AsArray().Select(p => Path.GetFileName(p!.GetValue<string>())))}").Order(StringComparer.Ordinal)));
        }

        // Recordings that start together each add the libraries for the recording folders, and
        // one of those libraries can be lost (a finding), so the folders are made once first.
        // A recording folder only gets its library once it exists.
        Directory.CreateDirectory(recordings);
        Directory.CreateDirectory(movies);
        Directory.CreateDirectory(series);
        await _factory.Services.GetRequiredService<IRecordingsManager>().CreateRecordingFolders();
        await NoteLibrariesAsync("for the recording folders", "Recorded Movies", "Recorded Shows", "Recordings");

        // Everything airs now and ends half a minute from now, so each recording ends by itself.
        var guide = Path.Combine(folder, "guide.xml");
        await File.WriteAllTextAsync(guide, XmlTv(DateTime.UtcNow), token);
        using (var response = await client.PostAsync(new Uri("/LiveTv/ListingProviders?validateListings=true", UriKind.Relative), new StringContent(LiveTvGuide.ListingsProviderJson(guide), Encoding.UTF8, "application/json"), token))
        {
            recorder.Note($"listings: {(int)response.StatusCode}");
        }

        await _factory.RunTaskAsync<RefreshGuideScheduledTask>();
        var airing = JsonNode.Parse(await client.GetStringAsync($"/LiveTv/Programs?userId={user}&isAiring=true", token))!["Items"]!.AsArray();
        recorder.Note("airing: " + string.Join(", ", airing.Select(p => $"{p!["Name"]} (kids {p["IsKids"]}, sports {p["IsSports"]}, news {p["IsNews"]}, movie {p["IsMovie"]}, series {p["IsSeries"]})").Order(StringComparer.Ordinal)));
        foreach (var program in airing)
        {
            var defaults = JsonNode.Parse(await client.GetStringAsync($"/LiveTv/Timers/Defaults?programId={program!["Id"]}", token))!;
            defaults["PrePaddingSeconds"] = 0;
            defaults["PostPaddingSeconds"] = 0;
            using var response = await client.PostAsync(new Uri("/LiveTv/Timers", UriKind.Relative), new StringContent(defaults.ToJsonString(), Encoding.UTF8, "application/json"), token);
            recorder.Note($"timer for {program["Name"]}: {(int)response.StatusCode}");
        }

        // Wait until every timer has gone: a finished recording's timer is removed.
        JsonArray timers = [];
        for (var attempt = 0; attempt < 900; attempt++)
        {
            timers = JsonNode.Parse(await client.GetStringAsync("/LiveTv/Timers", token))!["Items"]!.AsArray();
            if (timers.Count == 0)
            {
                break;
            }

            await Task.Delay(100, token);
        }

        recorder.Note("timers left: " + string.Join(", ", timers.Select(t => $"{t!["Name"]}={t["Status"]}").Order(StringComparer.Ordinal)));
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        static string Dates(string text)
            => System.Text.RegularExpressions.Regex.Replace(text, @"\d{4}[-_]\d{2}[-_]\d{2}([ T_]\d{2}[:_]\d{2}([:_]\d{2})?)?", "<date>");

        void NoteFiles(string title)
        {
            recorder.Note("-- files " + title);
            var files = Directory.GetFiles(folder, "*", SearchOption.AllDirectories)
                .Select(f => (Path: f, Shown: Dates(Path.GetRelativePath(folder, f).Replace('\\', '/'))))
                .Where(f => f.Shown != "guide.xml")
                .OrderBy(f => f.Shown, StringComparer.Ordinal);
            foreach (var (path, shown) in files)
            {
                recorder.Note(shown);
                if (shown.EndsWith(".nfo", StringComparison.Ordinal))
                {
                    recorder.Note(Dates(File.ReadAllText(path)).ReplaceLineEndings("\n").TrimEnd());
                }
            }
        }

        NoteFiles("after recording");
        await NoteLibrariesAsync("after recording", "Recorded Movies", "Recorded Shows", "Recordings");

        // The folders of their own given up: their libraries go.
        await SetOptionsAsync("own folders cleared", o =>
        {
            o["MovieRecordingPath"] = string.Empty;
            o["SeriesRecordingPath"] = string.Empty;
        });
        await NoteLibrariesAsync("after clearing the folders of their own", "Recordings");

        recorder.Verify(Suite, "flow-recording-paths");
    }

    private static string XmlTv(DateTime now)
    {
        string Time(double seconds) => now.AddSeconds(seconds).ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + " +0000";

        var xml = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<tv generator-info-name=\"acceptance\">\n");
        foreach (var (id, name, _, _) in _channels)
        {
            xml.Append(CultureInfo.InvariantCulture, $"  <channel id=\"{id}\"><display-name lang=\"en\">{name}</display-name></channel>\n");
        }

        foreach (var (id, _, _, programme) in _channels)
        {
            xml.Append(CultureInfo.InvariantCulture, $"  <programme start=\"{Time(-600)}\" stop=\"{Time(30)}\" channel=\"{id}\">{programme}</programme>\n");
        }

        return xml.Append("</tv>\n").ToString();
    }

#pragma warning disable CA1034 // The suite's xUnit class fixture; nested to keep it with its only user
    /// <summary>
    /// The acceptance server with the suite's tuner.
    /// </summary>
    public sealed class PathTunerFactory : AcceptanceApplicationFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services => services.AddSingleton<ITunerHost, PathTuner>());
        }
    }
#pragma warning restore CA1034

    /// <summary>
    /// A tuner whose channels stream the upstream stub's files.
    /// </summary>
    internal sealed class PathTuner : ITunerHost
    {
        public string Name => "Path Tuner";

        public string Type => "acceptance-paths";

        public bool IsSupported => true;

        public Task<List<ChannelInfo>> GetChannels(bool enableCache, CancellationToken cancellationToken)
            => Task.FromResult(_channels.Select(c => new ChannelInfo
            {
                Id = "pathtuner_" + c.Id,
                Name = c.Name,
                Number = c.Number,
                TunerChannelId = c.Id,
                ChannelType = ChannelType.TV,
                Path = UpstreamStub.FilesUrl + c.Id + ".ts",
                TunerHostId = "path-tuner"
            }).ToList());

        public Task<ILiveStream> GetChannelStream(string channelId, string streamId, IList<ILiveStream> currentLiveStreams, CancellationToken cancellationToken)
            => Task.FromException<ILiveStream>(new FileNotFoundException("The path tuner opens no streams"));

        public Task<List<MediaSourceInfo>> GetChannelStreamMediaSources(string channelId, CancellationToken cancellationToken)
        {
            var channel = _channels.FirstOrDefault(c => "pathtuner_" + c.Id == channelId);
            if (channel.Id is null)
            {
                return Task.FromResult(new List<MediaSourceInfo>());
            }

            return Task.FromResult(new List<MediaSourceInfo>
            {
                new()
                {
                    Id = "source-" + channel.Id,
                    Path = UpstreamStub.FilesUrl + channel.Id + ".ts",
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
