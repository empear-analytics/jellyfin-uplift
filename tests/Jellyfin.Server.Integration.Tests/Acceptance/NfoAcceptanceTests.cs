using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Acceptance tests for libraries of real files with NFO metadata: a scan that reads movies, a
/// series with its season and episodes, and an artist with an album, from their files and NFO
/// files; and edits over HTTP that the NFO saver writes back to the NFO files.
/// </summary>
/// <remarks>
/// A class of its own, with libraries of its own. Every remote metadata and image fetcher is
/// turned off, for the libraries and for items outside them (people, genres, studios), so a scan
/// stays off the network. The media files are not real media, so probing them fails; what the
/// recording shows comes from the files' names and the NFO files. Set
/// JELLYFIN_ACCEPTANCE_RECORD=1 to (re)record.
/// </remarks>
[TestCaseOrderer(typeof(OrdinalTestCaseOrderer))]
public sealed partial class NfoAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "Nfo";

    private const string MovieNfo = """
        <?xml version="1.0" encoding="utf-8" standalone="yes"?>
        <movie>
          <title>Alpha</title>
          <originaltitle>Alfa</originaltitle>
          <sorttitle>Alpha, The First</sorttitle>
          <year>2001</year>
          <premiered>2001-04-05</premiered>
          <plot>The first movie, read from its NFO file.</plot>
          <outline>A short outline.</outline>
          <tagline>First of all.</tagline>
          <runtime>101</runtime>
          <mpaa>PG-13</mpaa>
          <customrating>Family</customrating>
          <rating>7.5</rating>
          <criticrating>81</criticrating>
          <ratings>
            <rating name="imdb" max="10" default="true"><value>7.6</value><votes>1000</votes></rating>
          </ratings>
          <genre>Drama</genre>
          <genre>Mystery</genre>
          <studio>Nfo Studio</studio>
          <country>Sweden</country>
          <tag>from-nfo</tag>
          <uniqueid type="imdb" default="true">tt0100001</uniqueid>
          <uniqueid type="tmdb">100001</uniqueid>
          <imdbid>tt0100001</imdbid>
          <set>
            <name>Greek Letters</name>
            <overview>Movies named after letters.</overview>
          </set>
          <director>Dee Rector</director>
          <credits>Wren Writer</credits>
          <actor>
            <name>Ann Actor</name>
            <role>Hero</role>
            <order>0</order>
            <type>Actor</type>
          </actor>
          <actor>
            <name>Gus Guest</name>
            <role>Sidekick</role>
            <order>1</order>
          </actor>
          <trailer>plugin://plugin.video.youtube/?action=play_video&amp;videoid=abc</trailer>
          <top250>12</top250>
          <lockdata>false</lockdata>
        </movie>
        """;

    private const string BetaNfo = """
        <?xml version="1.0" encoding="utf-8"?>
        <movie>
          <title>Beta</title>
          <year>2002</year>
          <plot><![CDATA[Second <b>movie</b>, with CDATA.]]></plot>
          <genre>Comedy / Drama</genre>
          <set>Greek Letters</set>
          <uniqueid type="tvdb">200002</uniqueid>
          <lockedfields>Name|Overview</lockedfields>
          <dateadded>2020-01-02 03:04:05</dateadded>
        </movie>
        https://www.imdb.com/title/tt0200002/
        """;

    private const string TvShowNfo = """
        <?xml version="1.0" encoding="utf-8"?>
        <tvshow>
          <title>Show N</title>
          <plot>A series read from tvshow.nfo.</plot>
          <status>Continuing</status>
          <premiered>2010-09-01</premiered>
          <airs_dayofweek>Wednesday</airs_dayofweek>
          <airs_time>21:00</airs_time>
          <genre>Science Fiction</genre>
          <studio>Nfo Network</studio>
          <uniqueid type="tvdb" default="true">300003</uniqueid>
          <episodeguide>{"tvdb": "300003"}</episodeguide>
          <displayorder>aired</displayorder>
          <actor><name>Ann Actor</name><role>Captain</role></actor>
        </tvshow>
        """;

    private const string SeasonNfo = """
        <?xml version="1.0" encoding="utf-8"?>
        <season>
          <title>The First Season</title>
          <seasonnumber>1</seasonnumber>
          <plot>Season one.</plot>
        </season>
        """;

    private const string EpisodeNfo = """
        <?xml version="1.0" encoding="utf-8"?>
        <episodedetails>
          <title>Pilot</title>
          <season>1</season>
          <episode>1</episode>
          <aired>2010-09-01</aired>
          <plot>The first episode.</plot>
          <director>Dee Rector</director>
          <credits>Wren Writer</credits>
          <uniqueid type="tvdb">300101</uniqueid>
          <airsbefore_season>2</airsbefore_season>
        </episodedetails>
        """;

    private const string DoubleEpisodeNfo = """
        <?xml version="1.0" encoding="utf-8"?>
        <episodedetails>
          <title>Two Parts, Part 1</title>
          <season>1</season>
          <episode>2</episode>
          <plot>The first half.</plot>
        </episodedetails>
        <episodedetails>
          <title>Two Parts, Part 2</title>
          <season>1</season>
          <episode>3</episode>
          <plot>The second half.</plot>
        </episodedetails>
        """;

    private const string ArtistNfo = """
        <?xml version="1.0" encoding="utf-8"?>
        <artist>
          <name>Band B</name>
          <biography>A band read from artist.nfo.</biography>
          <formed>1999</formed>
          <genre>Rock</genre>
          <musicbrainzartistid>11111111-2222-3333-4444-555555555555</musicbrainzartistid>
          <album><title>Record R</title><year>2005</year></album>
        </artist>
        """;

    private const string AlbumNfo = """
        <?xml version="1.0" encoding="utf-8"?>
        <album>
          <title>Record R</title>
          <artist>Band B</artist>
          <albumartist>Band B</albumartist>
          <year>2005</year>
          <releasedate>2005-06-07</releasedate>
          <genre>Rock</genre>
          <review>An album read from album.nfo.</review>
          <musicbrainzalbumid>66666666-7777-8888-9999-000000000000</musicbrainzalbumid>
          <track><position>1</position><title>Song One</title><duration>3:30</duration></track>
        </album>
        """;

    private const string Fields = "Overview,Genres,Studios,Tags,Taglines,People,ProviderIds,OriginalTitle,ProductionLocations,SortName,CustomRating,Path,LockedFields,RemoteTrailers,AirTime,DisplayOrder";

    private static readonly SemaphoreSlim _lock = new(1, 1);
    private static readonly System.Collections.Generic.Dictionary<AcceptanceApplicationFactory, string> _roots = [];

    private readonly AcceptanceApplicationFactory _factory;

    public NfoAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ScannedLibrary_MatchesRecording()
    {
        await EnsureLibraryAsync();
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var user = await UserIdAsync(client);
        string Query(string types, string extra = "") => $"/Items?userId={user}&recursive=true&includeItemTypes={types}&sortBy=SortName&fields={Fields}{extra}";

        await recorder.SendAsync(HttpMethod.Get, Query("Movie"));
        await recorder.SendAsync(HttpMethod.Get, Query("BoxSet"));
        await recorder.SendAsync(HttpMethod.Get, Query("Series,Season"));
        await recorder.SendAsync(HttpMethod.Get, Query("Episode", "&sortBy=ParentIndexNumber,IndexNumber"));
        await recorder.SendAsync(HttpMethod.Get, Query("MusicArtist,MusicAlbum,Audio"));
        await recorder.SendAsync(HttpMethod.Get, $"/Artists?userId={user}&fields=Overview,Genres,ProviderIds");
        await recorder.SendAsync(HttpMethod.Get, $"/Persons?userId={user}&sortBy=SortName");
        await recorder.SendAsync(HttpMethod.Get, $"/Genres?userId={user}&sortBy=SortName");
        await recorder.SendAsync(HttpMethod.Get, $"/Studios?userId={user}&sortBy=SortName");

        recorder.Verify(Suite, "flow-scanned-library");
    }

    [Fact]
    public async Task SavedNfo_MatchesRecording()
    {
        var root = await EnsureLibraryAsync();
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var user = await UserIdAsync(client);

        async Task<JsonObject> Find(string type, string name)
        {
            var items = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes={type}&searchTerm={Uri.EscapeDataString(name)}&fields={Fields}", TestContext.Current.CancellationToken))!["Items"]!.AsArray();
            var id = items.First(i => i!["Name"]!.GetValue<string>() == name)!["Id"]!.GetValue<string>();
            return JsonNode.Parse(await client.GetStringAsync($"/Items/{id}?userId={user}&fields={Fields}", TestContext.Current.CancellationToken))!.AsObject();
        }

        async Task Edit(string nfo, JsonObject item, Action<JsonObject> change)
        {
            change(item);
            await recorder.SendAsync(HttpMethod.Post, $"/Items/{item["Id"]}", item.ToJsonString());
            NoteFile(recorder, root, nfo);
        }

        recorder.Note("-- a movie, in a folder of its own: movie.nfo");
        await Edit(Path.Combine("movies", "Gamma (2003)", "movie.nfo"), await Find("Movie", "Gamma (2003)"), m =>
        {
            m["Overview"] = "Written by the NFO saver.";
            m["Genres"] = new JsonArray("Thriller");
            m["Tags"] = new JsonArray("saved");
            m["OfficialRating"] = "R";
            m["ProviderIds"] = new JsonObject { ["Imdb"] = "tt0300003", ["Tmdb"] = "300003" };
            m["People"] = new JsonArray(new JsonObject { ["Name"] = "Ann Actor", ["Role"] = "Villain", ["Type"] = "Actor" }, new JsonObject { ["Name"] = "Dee Rector", ["Type"] = "Director" });
            m["Taglines"] = new JsonArray("Third time lucky.");
            m["LockedFields"] = new JsonArray("Genres");
        });

        recorder.Note("-- a movie whose NFO file is named after it");
        await Edit(Path.Combine("movies", "Beta (2002)", "Beta (2002).nfo"), await Find("Movie", "Beta"), m => m["Overview"] = "Overwritten.");

        recorder.Note("-- the series, an episode, the album and the artist");
        await Edit(Path.Combine("tvshows", "Show N", "tvshow.nfo"), await Find("Series", "Show N"), s =>
        {
            s["Status"] = "Ended";
            s["EndDate"] = "2015-01-01T00:00:00.0000000Z";
        });
        await Edit(Path.Combine("tvshows", "Show N", "Season 01", "Show N - S01E01 - Pilot.nfo"), await Find("Episode", "Pilot"), e => e["Overview"] = "The pilot, edited.");
        await Edit(Path.Combine("tvshows", "Show N", "Season 01", "season.nfo"), await Find("Season", "Season 1"), s => s["Overview"] = "Season one, edited.");
        await Edit(Path.Combine("music", "Band B", "Record R", "album.nfo"), await Find("MusicAlbum", "Record R"), a => a["Overview"] = "Edited album.");
        await Edit(Path.Combine("music", "Band B", "artist.nfo"), await Find("MusicArtist", "Band B"), a => a["Overview"] = "Edited band.");

        recorder.Note("-- a full refresh reads the saved NFO file again");
        var gamma = await Find("Movie", "Gamma (2003)");
        await _factory.WhileRefreshingAsync(() => recorder.SendAsync(HttpMethod.Post, $"/Items/{gamma["Id"]}/Refresh?metadataRefreshMode=FullRefresh&imageRefreshMode=None&replaceAllMetadata=true"));
        await recorder.SendAsync(HttpMethod.Get, $"/Items/{gamma["Id"]}?userId={user}&fields={Fields}");

        recorder.Verify(Suite, "flow-saved-nfo");
    }

    [GeneratedRegex(@"\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}")]
    private static partial Regex NfoTimePattern();

    private static void NoteFile(HttpRecorder recorder, string root, string relative)
    {
        var path = Path.Combine(root, relative);
        var text = File.Exists(path) ? File.ReadAllText(path) : "(no file)";
        recorder.Note($"-- {relative.Replace('\\', '/')}:\n{NfoTimePattern().Replace(text.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd(), "<time>")}");
    }

    private static async Task<string> UserIdAsync(HttpClient client)
        => JsonNode.Parse(await client.GetStringAsync("/Users/Me", TestContext.Current.CancellationToken))!["Id"]!.GetValue<string>();

    private async Task<string> EnsureLibraryAsync()
    {
        await _lock.WaitAsync(TestContext.Current.CancellationToken);
        try
        {
            if (!_roots.TryGetValue(_factory, out var root))
            {
                root = await CreateLibraryAsync();
                _roots[_factory] = root;
            }

            return root;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// Writes the files, turns every remote fetcher off, adds a movie, a TV and a music library
    /// that save NFO files, and scans them.
    /// </summary>
    private async Task<string> CreateLibraryAsync()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "nfo-" + Path.GetFileName(_factory.Root));
        void Write(string relative, string text)
        {
            var path = Path.Combine(root, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
        }

        Write(Path.Combine("movies", "Alpha (2001)", "Alpha (2001).mkv"), "not really a video");
        Write(Path.Combine("movies", "Alpha (2001)", "movie.nfo"), MovieNfo);
        Write(Path.Combine("movies", "Beta (2002)", "Beta (2002).mkv"), "not really a video");
        Write(Path.Combine("movies", "Beta (2002)", "Beta (2002).nfo"), BetaNfo);
        Write(Path.Combine("movies", "Gamma (2003)", "Gamma (2003).mkv"), "not really a video");
        Write(Path.Combine("tvshows", "Show N", "tvshow.nfo"), TvShowNfo);
        Write(Path.Combine("tvshows", "Show N", "Season 01", "season.nfo"), SeasonNfo);
        Write(Path.Combine("tvshows", "Show N", "Season 01", "Show N - S01E01 - Pilot.mkv"), "not really a video");
        Write(Path.Combine("tvshows", "Show N", "Season 01", "Show N - S01E01 - Pilot.nfo"), EpisodeNfo);
        Write(Path.Combine("tvshows", "Show N", "Season 01", "Show N - S01E02-E03.mkv"), "not really a video");
        Write(Path.Combine("tvshows", "Show N", "Season 01", "Show N - S01E02-E03.nfo"), DoubleEpisodeNfo);
        Write(Path.Combine("music", "Band B", "artist.nfo"), ArtistNfo);
        Write(Path.Combine("music", "Band B", "Record R", "album.nfo"), AlbumNfo);
        Write(Path.Combine("music", "Band B", "Record R", "01 - Song One.flac"), "fLaC not really audio");
        Write(Path.Combine("music", "Band B", "Record R", "02 - Song Two.flac"), "fLaC not really audio");

        OfflineLibraries.DisableRemoteFetchers(_factory);
        foreach (var (name, type) in new[] { ("Nfo Movies", "movies"), ("Nfo Shows", "tvshows"), ("Nfo Music", "music") })
        {
            await OfflineLibraries.AddAsync(_factory, client, name, type, Path.Combine(root, type), saveNfo: true);
        }

        await _factory.ScanLibraryAsync();
        return root;
    }
}
