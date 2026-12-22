using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Acceptance tests for the read-only HTTP endpoints of the controllers that no other test
/// reaches: genres, studios, years, artists, filters, search, instant mixes, TV shows, suggestions,
/// channels and so on. Each case sends one request to the in-memory server and compares the status
/// and the JSON response with its recording.
/// </summary>
/// <remarks>
/// These protect the refactoring campaign (docs/refactoring/). They call the HTTP API only, so
/// the controllers' structure can change freely. Ids are numbered by first appearance and
/// timestamps are masked, so recordings do not depend on the machine. Set
/// JELLYFIN_ACCEPTANCE_RECORD=1 to (re)record.
/// </remarks>
[TestCaseOrderer(typeof(OrdinalTestCaseOrderer))]
public sealed class ControllerReadAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "Controllers";

    private static readonly Dictionary<string, Func<AcceptanceLibrary, string>> _cases = new(StringComparer.Ordinal)
    {
        ["genres"] = _ => "/Genres",
        ["genres-by-name"] = _ => "/Genres/Drama",
        ["genres-movies-only"] = _ => "/Genres?includeItemTypes=Movie&sortBy=SortName&sortOrder=Descending&limit=1",
        ["genres-unknown"] = _ => "/Genres/NoSuchGenre",
        ["music-genres"] = _ => "/MusicGenres",
        ["music-genre-by-name"] = _ => "/MusicGenres/Rock",
        ["studios"] = _ => "/Studios",
        ["studio-by-name"] = _ => "/Studios/Studio One",
        ["years"] = _ => "/Years",
        ["years-descending"] = _ => "/Years?sortOrder=Descending&startIndex=1&limit=2",
        ["year-2024"] = _ => "/Years/2024",
        ["artists"] = _ => "/Artists",
        ["artists-with-fields"] = _ => "/Artists?fields=Genres,DateCreated&enableUserData=true&limit=5",
        ["album-artists"] = _ => "/Artists/AlbumArtists",
        ["artist-by-name"] = _ => "/Artists/Zzyzx Acceptance Quartet",
        ["artist-unknown"] = _ => "/Artists/Nobody",
        ["filters-all"] = _ => "/Items/Filters",
        ["filters-movies"] = l => $"/Items/Filters?parentId={l.Folders["movies"].Id}&includeItemTypes=Movie",
        ["filters2-all"] = _ => "/Items/Filters2",
        ["filters2-music"] = l => $"/Items/Filters2?parentId={l.Folders["music"].Id}&isAiring=false&isMovie=false",
        ["search-movie"] = _ => "/Search/Hints?searchTerm=Movie",
        ["search-limited-types"] = _ => "/Search/Hints?searchTerm=Track&includeItemTypes=Audio&limit=2",
        ["search-media-types"] = _ => "/Search/Hints?searchTerm=a&mediaTypes=Audio&includeArtists=false&includeGenres=true&includeStudios=true",
        ["search-nothing"] = _ => "/Search/Hints?searchTerm=zzzzzz",
        ["instant-mix-song"] = l => $"/Songs/{l.Tracks[0].Id}/InstantMix?limit=50",
        ["instant-mix-album"] = l => $"/Albums/{l.Album.Id}/InstantMix?limit=50",
        ["instant-mix-item"] = l => $"/Items/{l.Tracks[1].Id}/InstantMix?limit=50&fields=Genres",
        ["instant-mix-artist"] = l => $"/Artists/{l.Artist.Id}/InstantMix?limit=50",
        ["instant-mix-artists-query"] = l => $"/Artists/InstantMix?id={l.Artist.Id}&limit=50",
        ["instant-mix-genre-name"] = _ => "/MusicGenres/Rock/InstantMix?limit=50",
        ["instant-mix-genre-query"] = l => $"/MusicGenres/InstantMix?id={l.Tracks[1].Id}&limit=50",
        ["instant-mix-unknown-item"] = _ => "/Items/00000000-0000-0000-0000-000000000001/InstantMix",
        ["shows-next-up"] = l => $"/Shows/NextUp?userId={l.UserId}",
        ["shows-next-up-series"] = l => $"/Shows/NextUp?userId={l.UserId}&seriesId={l.Series.Id}&limit=2",
        ["shows-upcoming"] = l => $"/Shows/Upcoming?userId={l.UserId}",
        ["shows-episodes"] = l => $"/Shows/{l.Series.Id}/Episodes?userId={l.UserId}",
        ["shows-episodes-season"] = l => $"/Shows/{l.Series.Id}/Episodes?userId={l.UserId}&season=1&startIndex=1&limit=1&fields=DateCreated",
        ["shows-episodes-start-item"] = l => $"/Shows/{l.Series.Id}/Episodes?userId={l.UserId}&startItemId={l.Episodes[1].Id}&sortBy=SortName",
        ["shows-seasons"] = l => $"/Shows/{l.Series.Id}/Seasons?userId={l.UserId}",
        ["shows-seasons-unknown"] = l => $"/Shows/{Guid.Empty}/Seasons?userId={l.UserId}",
        ["movie-recommendations"] = l => $"/Movies/Recommendations?userId={l.UserId}&categoryLimit=2&itemLimit=2",
        ["trailers"] = _ => "/Trailers",
        ["suggestions"] = l => $"/Items/Suggestions?userId={l.UserId}",
        ["suggestions-movies"] = l => $"/Items/Suggestions?userId={l.UserId}&mediaType=Video&type=Movie&limit=50",
        ["suggestions-of-user"] = l => $"/Users/{l.UserId}/Suggestions?mediaType=Audio",
        ["channels"] = _ => "/Channels",
        ["channels-features"] = _ => "/Channels/Features",
        ["channels-latest"] = l => $"/Channels/Items/Latest?userId={l.UserId}",
        ["lyrics-of-track"] = l => $"/Audio/{l.Tracks[0].Id}/Lyrics",
        ["lyrics-remote-search"] = l => $"/Audio/{l.Tracks[0].Id}/RemoteSearch/Lyrics",
        ["environment-default-browser"] = _ => "/Environment/DefaultDirectoryBrowser",
        ["sessions"] = _ => "/Sessions",
        ["sessions-controllable"] = l => $"/Sessions?controllableByUserId={l.UserId}",
        ["scheduled-tasks-unknown"] = _ => "/ScheduledTasks/no-such-task",

        // LibraryController and UserLibraryController.
        ["library-media-folders"] = _ => "/Library/MediaFolders",
        ["library-media-folders-visible"] = _ => "/Library/MediaFolders?isHidden=false",
        ["library-physical-paths"] = _ => "/Library/PhysicalPaths",
        ["library-available-options"] = _ => "/Libraries/AvailableOptions",
        ["item-counts"] = l => $"/Items/Counts?userId={l.UserId}",
        ["item-ancestors"] = l => $"/Items/{l.Episodes[0].Id}/Ancestors?userId={l.UserId}",
        ["item-theme-songs"] = l => $"/Items/{l.Movies[0].Id}/ThemeSongs?userId={l.UserId}",
        ["item-theme-videos"] = l => $"/Items/{l.Movies[0].Id}/ThemeVideos?userId={l.UserId}&inheritFromParent=true",
        ["item-theme-media"] = l => $"/Items/{l.Series.Id}/ThemeMedia?userId={l.UserId}&inheritFromParent=true",
        ["item-collections"] = l => $"/Items/{l.Movies[0].Id}/Collections",
        ["item-file-missing"] = l => $"/Items/{l.Movies[0].Id}/File",
        ["item-download-missing"] = l => $"/Items/{l.Movies[0].Id}/Download",
        ["similar-items"] = l => $"/Items/{l.Movies[1].Id}/Similar?userId={l.UserId}&limit=3",
        ["similar-movies"] = l => $"/Movies/{l.Movies[1].Id}/Similar?userId={l.UserId}&limit=3&fields=Genres",
        ["similar-shows"] = l => $"/Shows/{l.Series.Id}/Similar?userId={l.UserId}",
        ["similar-albums"] = l => $"/Albums/{l.Album.Id}/Similar?userId={l.UserId}",
        ["similar-artists"] = l => $"/Artists/{l.Artist.Id}/Similar?userId={l.UserId}",
        ["similar-trailers"] = l => $"/Trailers/{l.Movies[0].Id}/Similar?userId={l.UserId}",
        ["similar-unknown"] = l => $"/Items/{Guid.Empty}/Similar?userId={l.UserId}",
        ["user-item"] = l => $"/Users/{l.UserId}/Items/{l.Movies[0].Id}",
        ["item"] = l => $"/Items/{l.Movies[1].Id}?userId={l.UserId}",
        ["item-episode"] = l => $"/Items/{l.Episodes[1].Id}?userId={l.UserId}",
        ["item-album"] = l => $"/Items/{l.Album.Id}?userId={l.UserId}",
        ["item-unknown"] = l => $"/Items/{Guid.Empty}?userId={l.UserId}",
        ["items-root"] = l => $"/Items/Root?userId={l.UserId}",
        ["user-items-root"] = l => $"/Users/{l.UserId}/Items/Root",
        ["item-intros"] = l => $"/Items/{l.Movies[0].Id}/Intros?userId={l.UserId}",
        ["item-local-trailers"] = l => $"/Items/{l.Movies[0].Id}/LocalTrailers?userId={l.UserId}",
        ["item-special-features"] = l => $"/Items/{l.Movies[0].Id}/SpecialFeatures?userId={l.UserId}",
        ["items-latest"] = l => $"/Items/Latest?userId={l.UserId}&limit=3",
        ["items-latest-ungrouped"] = l => $"/Items/Latest?userId={l.UserId}&limit=4&groupItems=false&includeItemTypes=Movie,Audio&fields=DateCreated",
        ["user-items-latest"] = l => $"/Users/{l.UserId}/Items/Latest?parentId={l.Folders["movies"].Id}&limit=2",
        ["user-views"] = l => $"/UserViews?userId={l.UserId}",
        ["user-views-hidden"] = l => $"/UserViews?userId={l.UserId}&includeHidden=true&includeExternalContent=false",
        ["user-views-of-user"] = l => $"/Users/{l.UserId}/Views",
        ["user-views-grouping"] = l => $"/UserViews/GroupingOptions?userId={l.UserId}",
        ["persons"] = _ => "/Persons",
        ["person-unknown"] = _ => "/Persons/Nobody",
        ["videos-additional-parts"] = l => $"/Videos/{l.Movies[0].Id}/AdditionalParts?userId={l.UserId}",

        // ItemsController queries.
        ["items-movies-by-name"] = l => $"/Items?userId={l.UserId}&recursive=true&includeItemTypes=Movie&sortBy=SortName&limit=3&fields=Genres,Studios",
        ["items-genre"] = l => $"/Items?userId={l.UserId}&recursive=true&genres=Drama&includeItemTypes=Movie&sortBy=SortName",
        ["items-year"] = l => $"/Items?userId={l.UserId}&recursive=true&years=2024,2022&includeItemTypes=Movie&sortBy=SortName",
        ["items-studio-name"] = l => $"/Items?userId={l.UserId}&recursive=true&studios=Studio One&includeItemTypes=Movie&sortBy=SortName",
        ["items-official-rating"] = l => $"/Items?userId={l.UserId}&recursive=true&officialRatings=PG&includeItemTypes=Movie&sortBy=SortName",
        ["items-max-rating"] = l => $"/Items?userId={l.UserId}&recursive=true&maxOfficialRating=PG&includeItemTypes=Movie&sortBy=SortName",
        ["items-tags"] = l => $"/Items?userId={l.UserId}&recursive=true&tags=tag2&includeItemTypes=Movie",
        ["items-community-rating"] = l => $"/Items?userId={l.UserId}&recursive=true&minCommunityRating=3&includeItemTypes=Movie&sortBy=CommunityRating&sortOrder=Descending",
        ["items-search-term"] = l => $"/Items?userId={l.UserId}&recursive=true&searchTerm=Movie 2",
        ["items-name-starts-with"] = l => $"/Items?userId={l.UserId}&recursive=true&nameStartsWith=Track&includeItemTypes=Audio&sortBy=SortName",
        ["items-name-less-than"] = l => $"/Items?userId={l.UserId}&recursive=true&nameLessThan=Movie 3&includeItemTypes=Movie&sortBy=SortName",
        ["items-name-starts-with-or-greater"] = l => $"/Items?userId={l.UserId}&recursive=true&nameStartsWithOrGreater=Movie 4&includeItemTypes=Movie&sortBy=SortName",
        ["items-premiere-date-desc"] = l => $"/Items?userId={l.UserId}&recursive=true&includeItemTypes=Movie&sortBy=PremiereDate&sortOrder=Descending&startIndex=1&limit=2",
        ["items-parent-series"] = l => $"/Items?userId={l.UserId}&parentId={l.Series.Id}&recursive=true&sortBy=SortName&fields=DateCreated",
        ["items-by-ids"] = l => $"/Items?userId={l.UserId}&ids={l.Movies[0].Id},{l.Tracks[0].Id},{l.Episodes[2].Id}&sortBy=SortName",
        ["items-exclude-types"] = l => $"/Items?userId={l.UserId}&recursive=true&excludeItemTypes=Audio,MusicAlbum,MusicArtist,Episode,Season,Series&sortBy=SortName",
        ["items-media-types-audio"] = l => $"/Items?userId={l.UserId}&recursive=true&mediaTypes=Audio&sortBy=SortName&enableTotalRecordCount=false",
        ["items-artist-ids"] = l => $"/Items?userId={l.UserId}&recursive=true&artistIds={l.Artist.Id}&includeItemTypes=Audio&sortBy=IndexNumber",
        ["items-album-artist-ids"] = l => $"/Items?userId={l.UserId}&recursive=true&albumArtistIds={l.Artist.Id}&includeItemTypes=MusicAlbum",
        ["items-is-played-false"] = l => $"/Items?userId={l.UserId}&recursive=true&isPlayed=false&includeItemTypes=Movie&limit=2",
        ["items-has-overview"] = l => $"/Items?userId={l.UserId}&recursive=true&hasOverview=true&includeItemTypes=Movie",
        ["items-collapse-box-sets"] = l => $"/Items?userId={l.UserId}&recursive=true&collapseBoxSetItems=true&includeItemTypes=Movie&limit=2",
        ["items-adjacent-to"] = l => $"/Items?userId={l.UserId}&parentId={l.Folders["movies"].Id}&adjacentTo={l.Movies[2].Id}&sortBy=SortName",
        ["items-is-3d"] = l => $"/Items?userId={l.UserId}&recursive=true&is3D=true&includeItemTypes=Movie",
        ["items-video-types"] = l => $"/Items?userId={l.UserId}&recursive=true&videoTypes=VideoFile&includeItemTypes=Movie&limit=1",
        ["items-image-types"] = l => $"/Items?userId={l.UserId}&recursive=true&imageTypes=Primary&includeItemTypes=Movie&enableImages=false",
        ["items-location-types"] = l => $"/Items?userId={l.UserId}&recursive=true&locationTypes=Virtual&includeItemTypes=Movie",
        ["items-parent-index"] = l => $"/Items?userId={l.UserId}&recursive=true&parentIndexNumber=1&includeItemTypes=Episode&sortBy=IndexNumber",
        ["items-min-date-last-saved"] = l => $"/Items?userId={l.UserId}&recursive=true&minDateLastSaved=2020-01-01T00:00:00Z&includeItemTypes=Movie&limit=1",
        ["items-year-unknown-user"] = _ => $"/Items?userId={Guid.NewGuid()}",
    };

    // Cases whose items come in a random order: instant mixes and suggestions. Their limits take
    // in every candidate, so that the set is fixed, and the recording sorts it.
    private static readonly HashSet<string> _unordered = new(StringComparer.Ordinal)
    {
        "instant-mix-song", "instant-mix-album", "instant-mix-item", "instant-mix-artist", "instant-mix-artists-query",
        "instant-mix-genre-name", "instant-mix-genre-query", "suggestions", "suggestions-movies", "suggestions-of-user"
    };

    private readonly AcceptanceApplicationFactory _factory;

    public ControllerReadAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    public static TheoryData<string> CaseIds => new(_cases.Keys.Order(StringComparer.Ordinal));

    [Theory]
    [MemberData(nameof(CaseIds))]
    public async Task Get_MatchesRecording(string caseId)
    {
        var library = await AcceptanceLibrary.GetAsync(_factory);
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);

        await recorder.SendAsync(HttpMethod.Get, _cases[caseId](library), unordered: _unordered.Contains(caseId));

        recorder.Verify(Suite, caseId);
    }
}
