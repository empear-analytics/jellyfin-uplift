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
        ["artist-by-name"] = _ => "/Artists/Artist A",
        ["artist-unknown"] = _ => "/Artists/Nobody",
        ["filters-all"] = _ => "/Items/Filters",
        ["filters-movies"] = l => $"/Items/Filters?parentId={l.Folders["movies"].Id}&includeItemTypes=Movie",
        ["filters2-all"] = _ => "/Items/Filters2",
        ["filters2-music"] = l => $"/Items/Filters2?parentId={l.Folders["music"].Id}&isAiring=false&isMovie=false",
        ["search-movie"] = _ => "/Search/Hints?searchTerm=Movie",
        ["search-limited-types"] = _ => "/Search/Hints?searchTerm=Track&includeItemTypes=Audio&limit=2",
        ["search-media-types"] = _ => "/Search/Hints?searchTerm=a&mediaTypes=Audio&includeArtists=false&includeGenres=true&includeStudios=true",
        ["search-nothing"] = _ => "/Search/Hints?searchTerm=zzzzzz",
        ["instant-mix-song"] = l => $"/Songs/{l.Tracks[0].Id}/InstantMix?limit=3",
        ["instant-mix-album"] = l => $"/Albums/{l.Album.Id}/InstantMix?limit=4",
        ["instant-mix-item"] = l => $"/Items/{l.Tracks[1].Id}/InstantMix?limit=2&fields=Genres",
        ["instant-mix-artist"] = l => $"/Artists/{l.Artist.Id}/InstantMix?limit=4",
        ["instant-mix-artists-query"] = l => $"/Artists/InstantMix?id={l.Artist.Id}&limit=4",
        ["instant-mix-genre-name"] = _ => "/MusicGenres/Rock/InstantMix?limit=4",
        ["instant-mix-genre-query"] = l => $"/MusicGenres/InstantMix?id={l.Tracks[1].Id}&limit=4",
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
        ["suggestions-movies"] = l => $"/Items/Suggestions?userId={l.UserId}&mediaType=Video&type=Movie&limit=3",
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

        await recorder.SendAsync(HttpMethod.Get, _cases[caseId](library));

        recorder.Verify(Suite, caseId);
    }
}
