using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Acceptance tests for the less common parts of NFO files: play state for the configured user,
/// artwork given by URL or by file, stream details, unique ids, ratings, and files that are only
/// provider links, links after the XML, or broken XML.
/// </summary>
/// <remarks>
/// A class of its own, with offline libraries of its own; the NFO user is the admin, and remote
/// artwork comes from the stub upstream server. Set JELLYFIN_ACCEPTANCE_RECORD=1 to (re)record.
/// </remarks>
[TestCaseOrderer(typeof(OrdinalTestCaseOrderer))]
public sealed class NfoDetailsAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "NfoDetails";

    private const string Png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==";

    private const string Fields = "fields=Path,Overview,Genres,Tags,Studios,People,ProviderIds,SortName,OriginalTitle,Taglines,ProductionLocations,CustomRating,OfficialRating,LockedFields,RemoteTrailers,DateCreated,MediaStreams,Width,Height&enableImages=true";

    private static readonly SemaphoreSlim _lock = new(1, 1);
    private static readonly System.Collections.Generic.HashSet<AcceptanceApplicationFactory> _scanned = [];

    private readonly AcceptanceApplicationFactory _factory;

    public NfoDetailsAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Movies_MatchRecording()
    {
        var user = await EnsureLibrariesAsync();
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        _factory.Upstream.Requests.Clear();

        var movies = await recorder.SendAsync(HttpMethod.Get, $"/Items?userId={user}&recursive=true&includeItemTypes=Movie&sortBy=Path&{Fields}");
        foreach (var movie in (JsonNode.Parse(movies)!["Items"] as JsonArray ?? []).OfType<JsonObject>())
        {
            await recorder.SendAsync(HttpMethod.Get, $"/Items/{movie["Id"]}/Images");
        }

        recorder.Verify(Suite, "flow-movies");
    }

    [Fact]
    public async Task Shows_MatchRecording()
    {
        var user = await EnsureLibrariesAsync();
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);

        await recorder.SendAsync(HttpMethod.Get, $"/Items?userId={user}&recursive=true&includeItemTypes=Series,Season,Episode&sortBy=Path&{Fields}", unordered: true);
        recorder.Verify(Suite, "flow-shows");
    }

    private async Task<string> EnsureLibrariesAsync()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", TestContext.Current.CancellationToken))!["Id"]!.GetValue<string>();
        await _lock.WaitAsync(TestContext.Current.CancellationToken);
        try
        {
            if (!_scanned.Add(_factory))
            {
                return user;
            }

            var png = Convert.FromBase64String(Png);
            UpstreamStub.Files["art/poster.png"] = (png, "image/png");
            UpstreamStub.Files["art/fanart.png"] = (png, "image/png");
            UpstreamStub.Files["art/logo.png"] = (png, "image/png");

            using (var content = new StringContent(
                JsonSerializer.Serialize(new { UserId = user, ReleaseDateFormat = "yyyy-MM-dd", SaveImagePathsInNfo = false, EnablePathSubstitution = false, EnableExtraThumbsDuplication = false }),
                System.Text.Encoding.UTF8,
                "application/json"))
            {
                using var response = await client.PostAsync(new Uri("/System/Configuration/xbmcmetadata", UriKind.Relative), content, TestContext.Current.CancellationToken);
                response.EnsureSuccessStatusCode();
            }

            var host = Path.GetFileName(_factory.Root);
            var movies = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "nfo-details-movies-" + host);
            var shows = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "nfo-details-shows-" + host);
            var art = UpstreamStub.FilesUrl + "art/";

            OfflineLibraries.Write(movies, "Rich (2010)/Rich (2010).mkv");
            OfflineLibraries.Write(movies, "Rich (2010)/local-poster.png", png);
            OfflineLibraries.Write(movies, "Rich (2010)/Rich (2010).nfo", $"""
                <?xml version="1.0" encoding="utf-8" standalone="yes"?>
                <movie>
                  <title>Rich</title>
                  <sortname>Rich, The</sortname>
                  <originaltitle>Riche</originaltitle>
                  <plot>A movie with a rich NFO.</plot>
                  <tagline>Rich in detail</tagline>
                  <language>fr</language>
                  <countrycode>FR</countrycode>
                  <country>France</country>
                  <watched>true</watched>
                  <playcount>3</playcount>
                  <lastplayed>2020-05-06 07:08:09</lastplayed>
                  <aspectratio>2.39:1</aspectratio>
                  <rating>7,5</rating>
                  <ratings>
                    <rating name="imdb" max="10" default="true"><value>8.1</value><votes>100</votes></rating>
                    <rating name="tomatometerallcritics" max="100"><value>91</value></rating>
                  </ratings>
                  <communityrating>6,5</communityrating>
                  <criticrating>77</criticrating>
                  <mpaa>Rated R</mpaa>
                  <customrating>Grown-ups</customrating>
                  <runtime>101</runtime>
                  <year>2010</year>
                  <premiered>2010-03-04</premiered>
                  <enddate>2010-12-31</enddate>
                  <studio>Rich Studio</studio>
                  <director>Dee Rector</director>
                  <credits>Credit Writer</credits>
                  <writer>Other Writer</writer>
                  <actor><name>Ann Actor</name><role>Lead</role><order>1</order><type>Actor</type><thumb>{art}poster.png</thumb></actor>
                  <actor><name>Gus Guest</name><role>Cameo</role><type>GuestStar</type></actor>
                  <trailer>plugin://plugin.video.youtube/play/?video_id=abc123</trailer>
                  <trailer>plugin://plugin.video.youtube/?action=play_video&amp;videoid=def456</trailer>
                  <genre>Drama / Thriller</genre>
                  <style>Noir</style>
                  <tag>nfo-details</tag>
                  <uniqueid type="imdb" default="true">tt0000010</uniqueid>
                  <uniqueid type="tmdb">1010</uniqueid>
                  <uniqueid type="custom-db">c-10</uniqueid>
                  <uniqueid type="tvdb"/>
                  <uniqueid>no-type</uniqueid>
                  <lockedfields>Cast|NoSuchField</lockedfields>
                  <dateadded>2001-02-03 04:05:06</dateadded>
                  <thumb aspect="poster">file://{Path.Combine(movies, "Rich (2010)", "local-poster.png")}</thumb>
                  <thumb aspect="banner">file://{Path.Combine(movies, "Rich (2010)", "no-such-banner.png")}</thumb>
                  <thumb aspect="clearlogo">{art}logo.png</thumb>
                  <thumb aspect="x.y">{art}ignored.png</thumb>
                  <thumb>not a url</thumb>
                  <thumb aspect="landscape"></thumb>
                  <fanart><thumb>{art}fanart.png</thumb></fanart>
                  <fanart/>
                  <fileinfo>
                    <streamdetails>
                      <video><codec>h264</codec><aspect>2.39</aspect><width>1920</width><height>800</height><durationinseconds>6060</durationinseconds><stereomode>left_right</stereomode></video>
                      <audio><codec>ac3</codec><language>fre</language><channels>6</channels></audio>
                      <subtitle><language>eng</language></subtitle>
                    </streamdetails>
                  </fileinfo>
                  <format3d>HSBS</format3d>
                  <unknownelement><nested>skipped</nested></unknownelement>
                </movie>
                """);
            OfflineLibraries.Write(movies, "Linked (2011)/Linked (2011).mkv");
            OfflineLibraries.Write(movies, "Linked (2011)/Linked (2011).nfo", "https://www.imdb.com/title/tt0000011/\nhttps://www.themoviedb.org/movie/1011-linked\n");
            OfflineLibraries.Write(movies, "Trailing (2012)/Trailing (2012).mkv");
            OfflineLibraries.Write(movies, "Trailing (2012)/Trailing (2012).nfo", "<movie><title>Trailing</title><year>2012</year></movie>\nhttps://www.imdb.com/title/tt0000012/");
            OfflineLibraries.Write(movies, "Broken (2013)/Broken (2013).mkv");
            OfflineLibraries.Write(movies, "Broken (2013)/Broken (2013).nfo", "<movie><title>Broken Title</title><plot>Before the break</plot><year>2013</movie></year>");
            OfflineLibraries.Write(movies, "Empty (2014)/Empty (2014).mkv");
            OfflineLibraries.Write(movies, "Empty (2014)/Empty (2014).nfo", string.Empty);

            OfflineLibraries.Write(shows, "Linked Show/tvshow.nfo", "https://thetvdb.com/?tab=series&id=121361\nhttps://www.themoviedb.org/tv/1399\nhttps://www.imdb.com/title/tt0000020/");
            OfflineLibraries.Write(shows, "Linked Show/Season 1/Linked Show S01E01.mkv");
            OfflineLibraries.Write(shows, "Rich Show/tvshow.nfo", """
                <tvshow>
                  <title>Rich Show</title>
                  <showtitle>Rich Show</showtitle>
                  <premiered>2015-01-02</premiered>
                  <enddate>2016-03-04</enddate>
                  <status>Ended</status>
                  <displayorder>absolute</displayorder>
                  <uniqueid type="tvdb">2020</uniqueid>
                  <uniqueid type="tvmaze">t-20</uniqueid>
                  <namedseason number="1">The Beginning</namedseason>
                  <namedseason number="x">Not a number</namedseason>
                  <season>3</season>
                  <episode>12</episode>
                  <genre>Comedy</genre>
                </tvshow>
                """);
            OfflineLibraries.Write(shows, "Rich Show/Season 1/season.nfo", "<season><title>Season Of Riches</title><seasonnumber>1</seasonnumber><plot>A season.</plot></season>");
            OfflineLibraries.Write(shows, "Rich Show/Season 1/Rich Show S01E01.mkv");
            OfflineLibraries.Write(shows, "Rich Show/Season 1/Rich Show S01E01.nfo", """
                <episodedetails>
                  <title>Pilot</title>
                  <season>1</season>
                  <episode>1</episode>
                  <aired>2015-01-02</aired>
                  <airsbefore_season>2</airsbefore_season>
                  <airsbefore_episode>3</airsbefore_episode>
                  <displayseason>1</displayseason>
                  <displayepisode>5</displayepisode>
                  <watched>false</watched>
                  <playcount>1</playcount>
                  <uniqueid type="tvdb">30001</uniqueid>
                </episodedetails>
                <episodedetails>
                  <title>Second Half</title>
                  <season>1</season>
                  <episode>2</episode>
                </episodedetails>
                """);

            OfflineLibraries.DisableRemoteFetchers(_factory);
            await OfflineLibraries.AddAsync(_factory, client, "Nfo Detail Movies", "movies", movies);
            await OfflineLibraries.AddAsync(_factory, client, "Nfo Detail Shows", "tvshows", shows);
            await _factory.ScanLibraryAsync();

            // The scan can leave refreshes queued (artwork, parents of new episodes); let them end.
            await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
            return user;
        }
        finally
        {
            _lock.Release();
        }
    }
}
