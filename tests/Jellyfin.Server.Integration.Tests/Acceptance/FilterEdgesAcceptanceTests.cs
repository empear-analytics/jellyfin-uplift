using System.Net.Http;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// The edges of the filters for a list of items: the old filters for a parent that is not a folder
/// and for trailers; the new filters for trailers, for movies, for series and seasons, for
/// episodes, for albums and for the other kinds of music, below a series without recursion, and
/// below a library. Recorded: each request and response.
/// </summary>
public sealed class FilterEdgesAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "FilterEdges";

    private readonly AcceptanceApplicationFactory _factory;

    public FilterEdgesAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task FilterEdges_MatchRecording()
    {
        var library = await AcceptanceLibrary.GetAsync(_factory);
        using var admin = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, admin);
        var user = library.UserId.ToString("N");
        var movie = library.Movies[0].Id.ToString("N");
        var series = library.Series.Id.ToString("N");
        var movies = library.Folders["movies"].Id.ToString("N");
        var music = library.Folders["music"].Id.ToString("N");

        recorder.Note("-- the old filters");
        await recorder.SendAsync(HttpMethod.Get, $"/Items/Filters?userId={user}&parentId={movie}");
        await recorder.SendAsync(HttpMethod.Get, $"/Items/Filters?userId={user}&includeItemTypes=Trailer");
        await recorder.SendAsync(HttpMethod.Get, $"/Items/Filters?userId={user}&parentId={movies}&includeItemTypes=Movie");

        recorder.Note("-- the new filters");
        await recorder.SendAsync(HttpMethod.Get, $"/Items/Filters2?userId={user}&includeItemTypes=Trailer");
        await recorder.SendAsync(HttpMethod.Get, $"/Items/Filters2?userId={user}&parentId={movies}&includeItemTypes=Movie");
        await recorder.SendAsync(HttpMethod.Get, $"/Items/Filters2?userId={user}&includeItemTypes=Series");
        await recorder.SendAsync(HttpMethod.Get, $"/Items/Filters2?userId={user}&parentId={series}&recursive=false&includeItemTypes=Season");
        await recorder.SendAsync(HttpMethod.Get, $"/Items/Filters2?userId={user}&includeItemTypes=Season&includeItemTypes=Episode");
        await recorder.SendAsync(HttpMethod.Get, $"/Items/Filters2?userId={user}&parentId={series}&includeItemTypes=Episode");
        await recorder.SendAsync(HttpMethod.Get, $"/Items/Filters2?userId={user}&parentId={music}&includeItemTypes=MusicAlbum");
        await recorder.SendAsync(HttpMethod.Get, $"/Items/Filters2?userId={user}&includeItemTypes=Audio");
        await recorder.SendAsync(HttpMethod.Get, $"/Items/Filters2?userId={user}&includeItemTypes=MusicArtist");
        await recorder.SendAsync(HttpMethod.Get, $"/Items/Filters2?userId={user}&includeItemTypes=MusicVideo");
        await recorder.SendAsync(HttpMethod.Get, $"/Items/Filters2?userId={user}&parentId={movie}&recursive=false");

        recorder.Verify(Suite, "flow-filter-edges");
    }
}
