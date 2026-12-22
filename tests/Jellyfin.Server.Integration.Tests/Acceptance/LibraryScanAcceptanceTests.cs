using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Acceptance tests for how a scan turns folders of files into items: movies with several
/// versions, extras, stacked parts, DVD and Blu-ray folders and ignored files; series with
/// specials, multi-episode files and dated episodes; music, books, photos and a mixed library.
/// </summary>
/// <remarks>
/// A class of its own, with libraries of its own, and no remote fetcher. The files are not real
/// media, so probing them fails; what the recording shows comes from the names of the files and
/// folders. Set JELLYFIN_ACCEPTANCE_RECORD=1 to (re)record.
/// </remarks>
[TestCaseOrderer(typeof(OrdinalTestCaseOrderer))]
public sealed class LibraryScanAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "LibraryScan";

    private const string Fields = "Path,MediaSources,SortName,ParentId,ProviderIds,ChildCount,SpecialFeatureCount,LocalTrailerCount,ExtraType";

    private static readonly SemaphoreSlim _lock = new(1, 1);
    private static readonly System.Collections.Generic.HashSet<AcceptanceApplicationFactory> _scanned = [];

    private static readonly string[] _movies =
    [
        "Plain Movie (2001)/Plain Movie (2001).mkv",
        "Versions (2002)/Versions (2002) - 1080p.mkv",
        "Versions (2002)/Versions (2002) - 720p.mkv",
        "Versions (2002)/Versions (2002) - Director's Cut.mkv",
        "Extras (2003)/Extras (2003).mkv",
        "Extras (2003)/Extras (2003)-trailer.mkv",
        "Extras (2003)/trailers/Teaser.mkv",
        "Extras (2003)/behind the scenes/Making Of.mkv",
        "Extras (2003)/deleted scenes/Cut.mkv",
        "Extras (2003)/featurettes/Feature.mkv",
        "Extras (2003)/interviews/Talk.mkv",
        "Extras (2003)/shorts/Short.mkv",
        "Extras (2003)/extras/Bonus.mkv",
        "Extras (2003)/Extras (2003)-sample.mkv",
        "Stacked (2004)/Stacked (2004) cd1.avi",
        "Stacked (2004)/Stacked (2004) cd2.avi",
        "Dvd Movie (2005)/VIDEO_TS/VIDEO_TS.IFO",
        "Dvd Movie (2005)/VIDEO_TS/VTS_01_1.VOB",
        "BluRay Movie (2006)/BDMV/index.bdmv",
        "BluRay Movie (2006)/BDMV/STREAM/00000.m2ts",
        "Three D (2007)/Three D (2007).3d.hsbs.mkv",
        "Ignored (2008)/.ignore",
        "Ignored (2008)/Ignored (2008).mkv",
        "Loose Movie 2009.mp4",
        "Tagged [imdbid-tt0099999] (2010)/Tagged (2010).mkv",
        "Collection/First Part (2011).mkv",
        "Collection/Second Part (2012).mkv",
        "Readme.txt"
    ];

    private static readonly string[] _shows =
    [
        "Plain Show/Season 1/Plain Show S01E01.mkv",
        "Plain Show/Season 1/Plain Show S01E02-E03.mkv",
        "Plain Show/Season 1/Plain Show 1x04.mkv",
        "Plain Show/Season 2/Plain Show - s02e01 - Return.mkv",
        "Plain Show/Specials/Plain Show S00E01.mkv",
        "Plain Show/Season 1/extras/Blooper.mkv",
        "Plain Show/Season 1/Plain Show S01E01-trailer.mkv",
        "Plain Show/theme.mp3",
        "Dated Show/Dated Show 2020-01-15.mkv",
        "Dated Show/Dated Show 2020-02-15.mkv",
        "Absolute Show/Absolute Show - 001.mkv",
        "Absolute Show/Absolute Show - 002.mkv",
        "Flat Show/Flat Show S03E07.mkv",
        "Flat Show/Flat Show S03E08.mkv",
        "Show With Year (1999)/Season 01/Show With Year (1999) S01E01.mkv"
    ];

    private static readonly string[] _music =
    [
        "Artist A/Album One (2000)/01 - First.mp3",
        "Artist A/Album One (2000)/02 - Second.mp3",
        "Artist A/Album Two/Disc 1/01 - Opening.flac",
        "Artist A/Album Two/Disc 2/01 - Closing.flac",
        "Artist A/Album Two/cover.jpg",
        "Various/Compilation/01 - Artist X - Song.m4a",
        "Loose Song.ogg"
    ];

    private static readonly string[] _books =
    [
        "Author A/Book One.epub",
        "Author A/Book Two.pdf",
        "Author B/Comic.cbz",
        "Audio Book/Chapter 1.mp3",
        "Audio Book/Chapter 2.mp3"
    ];

    private static readonly string[] _photos =
    [
        "Trip/photo1.jpg",
        "Trip/photo2.png",
        "Trip/clip.mp4",
        "Trip/Day Two/photo3.jpeg",
        "loose.gif"
    ];

    private static readonly string[] _mixed =
    [
        "Some Movie (2015).mkv",
        "Some Folder/Another Movie (2016).mkv",
        "Some Folder/Song.mp3",
        "Some Folder/picture.jpg"
    ];

    private readonly AcceptanceApplicationFactory _factory;

    public LibraryScanAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Movies_MatchRecording()
    {
        await EnsureScannedAsync();
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client) { MaskEtags = true };
        var user = await UserIdAsync(client);
        var library = await LibraryIdAsync(client, user, "Scan Movies");

        await recorder.SendAsync(HttpMethod.Get, $"/Items?userId={user}&parentId={library}&recursive=true&sortBy=SortName,Path&fields={Fields}", unordered: true);
        foreach (var name in new[] { "Versions", "Extras", "Stacked" })
        {
            var id = await ItemIdAsync(client, user, "Movie", name);
            recorder.Note($"-- {name}");
            await recorder.SendAsync(HttpMethod.Get, $"/Items/{id}?userId={user}&fields={Fields}");
            await recorder.SendAsync(HttpMethod.Get, $"/Items/{id}/SpecialFeatures?userId={user}", unordered: true);
            await recorder.SendAsync(HttpMethod.Get, $"/Items/{id}/LocalTrailers?userId={user}", unordered: true);
            await recorder.SendAsync(HttpMethod.Get, $"/Videos/{id}/AdditionalParts?userId={user}", unordered: true);
            await recorder.SendAsync(HttpMethod.Get, $"/Items/{id}/PlaybackInfo?userId={user}");
        }

        recorder.Verify(Suite, "flow-movies");
    }

    [Fact]
    public async Task Shows_MatchRecording()
    {
        await EnsureScannedAsync();
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client) { MaskEtags = true };
        var user = await UserIdAsync(client);
        var library = await LibraryIdAsync(client, user, "Scan Shows");

        await recorder.SendAsync(HttpMethod.Get, $"/Items?userId={user}&parentId={library}&recursive=true&sortBy=SortName,Path&fields={Fields},IndexNumberEnd", unordered: true);
        foreach (var name in new[] { "Plain Show", "Dated Show", "Absolute Show", "Flat Show" })
        {
            var id = await ItemIdAsync(client, user, "Series", name);
            recorder.Note($"-- {name}");
            await recorder.SendAsync(HttpMethod.Get, $"/Shows/{id}/Seasons?userId={user}&fields=Path");
            await recorder.SendAsync(HttpMethod.Get, $"/Shows/{id}/Episodes?userId={user}&fields=Path");
            await recorder.SendAsync(HttpMethod.Get, $"/Items/{id}/ThemeMedia?userId={user}&inheritFromParent=true");
        }

        var plain = await ItemIdAsync(client, user, "Series", "Plain Show");
        await recorder.SendAsync(HttpMethod.Get, $"/Shows/{plain}/Episodes?userId={user}&season=1&fields=Path");
        await recorder.SendAsync(HttpMethod.Get, $"/Shows/{plain}/Episodes?userId={user}&season=0&fields=Path");
        await recorder.SendAsync(HttpMethod.Get, $"/Shows/{plain}/Episodes?userId={user}&isMissing=false&startIndex=1&limit=2");
        await recorder.SendAsync(HttpMethod.Get, $"/Shows/NextUp?userId={user}&seriesId={plain}");
        await recorder.SendAsync(HttpMethod.Get, $"/Shows/Upcoming?userId={user}");

        recorder.Verify(Suite, "flow-shows");
    }

    [Fact]
    public async Task OtherLibraries_MatchRecording()
    {
        await EnsureScannedAsync();
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client) { MaskEtags = true };
        var user = await UserIdAsync(client);

        foreach (var name in new[] { "Scan Music", "Scan Books", "Scan Photos", "Scan Mixed" })
        {
            var library = await LibraryIdAsync(client, user, name);
            recorder.Note($"-- {name}");
            await recorder.SendAsync(HttpMethod.Get, $"/Items?userId={user}&parentId={library}&recursive=true&sortBy=SortName,Path&fields={Fields}", unordered: true);
            await recorder.SendAsync(HttpMethod.Get, $"/Items?userId={user}&parentId={library}&sortBy=SortName&fields=Path", unordered: true);
        }

        await recorder.SendAsync(HttpMethod.Get, $"/Artists?userId={user}&sortBy=SortName");
        await recorder.SendAsync(HttpMethod.Get, $"/Artists/AlbumArtists?userId={user}&sortBy=SortName");
        var album = await ItemIdAsync(client, user, "MusicAlbum", "Album Two");
        await recorder.SendAsync(HttpMethod.Get, $"/Items?userId={user}&parentId={album}&sortBy=ParentIndexNumber,IndexNumber,SortName&fields=Path");
        await recorder.SendAsync(HttpMethod.Get, $"/Users/{user}/Views?includeExternalContent=false");
        await recorder.SendAsync(HttpMethod.Get, $"/UserViews/GroupingOptions?userId={user}");

        recorder.Verify(Suite, "flow-other-libraries");
    }

    private static async Task<string> UserIdAsync(HttpClient client)
        => JsonNode.Parse(await client.GetStringAsync("/Users/Me", TestContext.Current.CancellationToken))!["Id"]!.GetValue<string>();

    private static async Task<string> LibraryIdAsync(HttpClient client, string user, string name)
    {
        var views = JsonNode.Parse(await client.GetStringAsync($"/UserViews?userId={user}", TestContext.Current.CancellationToken))!["Items"]!.AsArray();
        return views.First(v => v!["Name"]!.GetValue<string>() == name)!["Id"]!.GetValue<string>();
    }

    private static async Task<string> ItemIdAsync(HttpClient client, string user, string type, string name)
    {
        var items = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes={type}&searchTerm={Uri.EscapeDataString(name)}", TestContext.Current.CancellationToken))!["Items"]!.AsArray();
        return items.OrderBy(i => i!["Name"]!.GetValue<string>().Length).First(i => i!["Name"]!.GetValue<string>().StartsWith(name, StringComparison.Ordinal))!["Id"]!.GetValue<string>();
    }

    private async Task EnsureScannedAsync()
    {
        await _lock.WaitAsync(TestContext.Current.CancellationToken);
        try
        {
            if (_scanned.Add(_factory))
            {
                await CreateLibrariesAsync();
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task CreateLibrariesAsync()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "scan-" + Path.GetFileName(_factory.Root));
        OfflineLibraries.DisableRemoteFetchers(_factory);
        var libraries = new (string Name, string? Type, string Folder, string[] Files)[]
        {
            ("Scan Movies", "movies", "movies", _movies),
            ("Scan Shows", "tvshows", "shows", _shows),
            ("Scan Music", "music", "music", _music),
            ("Scan Books", "books", "books", _books),
            ("Scan Photos", "homevideos", "photos", _photos),
            ("Scan Mixed", null, "mixed", _mixed)
        };
        foreach (var (name, type, folder, files) in libraries)
        {
            var path = Path.Combine(root, folder);
            foreach (var file in files)
            {
                OfflineLibraries.Write(path, file);
            }

            await OfflineLibraries.AddAsync(_factory, client, name, type, path);
        }

        await _factory.ScanLibraryAsync();
    }
}
