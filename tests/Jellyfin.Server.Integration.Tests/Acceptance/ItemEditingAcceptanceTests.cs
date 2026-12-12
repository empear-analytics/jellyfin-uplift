using System;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Acceptance tests for editing items over HTTP: the metadata editor's information, updating an
/// item's metadata, people and locks, a folder's content type, and the external ids an item takes.
/// </summary>
/// <remarks>
/// A class of its own, so its edits to the shared library do not show in other recordings. No
/// remote metadata search, which would need the network. Set JELLYFIN_ACCEPTANCE_RECORD=1 to
/// (re)record.
/// </remarks>
[TestCaseOrderer(typeof(OrdinalTestCaseOrderer))]
public sealed class ItemEditingAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "ItemEditing";

    private readonly AcceptanceApplicationFactory _factory;

    public ItemEditingAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task EditMovie_MatchesRecording()
    {
        var library = await AcceptanceLibrary.GetAsync(_factory);
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var movie = library.Movies[2].Id;
        var user = library.UserId;

        await recorder.SendAsync(HttpMethod.Get, $"/Items/{movie}/MetadataEditor");
        await recorder.SendAsync(HttpMethod.Get, $"/Items/{movie}/ExternalIdInfos");
        var dto = JsonNode.Parse(await recorder.SendAsync(HttpMethod.Get, $"/Items/{movie}?userId={user}&fields=Overview,Genres,Tags,Studios,People,ProviderIds,Taglines,ProductionLocations"))!.AsObject();

        dto["Name"] = "Movie 3, edited";
        dto["OriginalTitle"] = "Movie Three";
        dto["ForcedSortName"] = "Three";
        dto["Overview"] = "An overview written in the editor.";
        dto["Genres"] = new JsonArray("Drama", "Mystery");
        dto["Tags"] = new JsonArray("edited");
        dto["Studios"] = new JsonArray(new JsonObject { ["Name"] = "Studio Three" });
        dto["Taglines"] = new JsonArray("A tagline.");
        dto["ProductionLocations"] = new JsonArray("Sweden");
        dto["OfficialRating"] = "PG-13";
        dto["CustomRating"] = "Family";
        dto["CommunityRating"] = 8.5;
        dto["CriticRating"] = 77;
        dto["ProductionYear"] = 1999;
        dto["PremiereDate"] = "1999-03-31T00:00:00.0000000Z";
        dto["ProviderIds"] = new JsonObject { ["Imdb"] = "tt0000003", ["Tmdb"] = "3" };
        dto["People"] = new JsonArray(
            new JsonObject { ["Name"] = "Dee Rector", ["Type"] = "Director" },
            new JsonObject { ["Name"] = "Ann Actor", ["Role"] = "Hero", ["Type"] = "Actor" });
        dto["LockedFields"] = new JsonArray("Genres", "Overview");
        dto["LockData"] = true;
        await recorder.SendAsync(HttpMethod.Post, $"/Items/{movie}", dto.ToJsonString());
        await recorder.SendAsync(HttpMethod.Get, $"/Items/{movie}?userId={user}&fields=Overview,Genres,Tags,Studios,People,ProviderIds,Taglines,ProductionLocations,SortName,OriginalTitle,CustomRating");
        await recorder.SendAsync(HttpMethod.Get, $"/Items/{movie}/MetadataEditor");
        await recorder.SendAsync(HttpMethod.Get, "/Persons?searchTerm=Ann");
        await recorder.SendAsync(HttpMethod.Get, "/Studios?searchTerm=Studio Three");

        dto["LockData"] = false;
        dto["LockedFields"] = new JsonArray();
        dto["People"] = new JsonArray();
        dto["Genres"] = new JsonArray();
        await recorder.SendAsync(HttpMethod.Post, $"/Items/{movie}", dto.ToJsonString());
        await recorder.SendAsync(HttpMethod.Get, $"/Items/{movie}?userId={user}&fields=Genres,People,LockedFields");

        await recorder.SendAsync(HttpMethod.Post, $"/Items/{Guid.Empty}", dto.ToJsonString());
        await recorder.SendAsync(HttpMethod.Get, $"/Items/{Guid.Empty}/MetadataEditor");
        await recorder.SendAsync(HttpMethod.Get, $"/Items/{Guid.Empty}/ExternalIdInfos");

        recorder.Verify(Suite, "flow-edit-movie");
    }

    [Fact]
    public async Task EditSeriesAndFolders_MatchRecording()
    {
        var library = await AcceptanceLibrary.GetAsync(_factory);
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var user = library.UserId;
        var series = library.Series.Id;

        await recorder.SendAsync(HttpMethod.Get, $"/Items/{series}/MetadataEditor");
        await recorder.SendAsync(HttpMethod.Get, $"/Items/{library.Episodes[0].Id}/MetadataEditor");
        await recorder.SendAsync(HttpMethod.Get, $"/Items/{library.Album.Id}/MetadataEditor");
        await recorder.SendAsync(HttpMethod.Get, $"/Items/{library.Tracks[0].Id}/ExternalIdInfos");

        var dto = JsonNode.Parse(await recorder.SendAsync(HttpMethod.Get, $"/Items/{series}?userId={user}&fields=Overview,Genres,Status,AirTime,AirDays"))!.AsObject();
        dto["Status"] = "Ended";
        dto["AirTime"] = "20:00";
        dto["AirDays"] = new JsonArray("Monday", "Thursday");
        dto["DisplayOrder"] = "absolute";
        dto["EndDate"] = "2020-01-01T00:00:00.0000000Z";
        await recorder.SendAsync(HttpMethod.Post, $"/Items/{series}", dto.ToJsonString());
        await recorder.SendAsync(HttpMethod.Get, $"/Items/{series}?userId={user}&fields=Status,AirTime,AirDays,DisplayOrder");

        var album = JsonNode.Parse(await recorder.SendAsync(HttpMethod.Get, $"/Items/{library.Album.Id}?userId={user}&fields=Genres"))!.AsObject();
        album["AlbumArtists"] = new JsonArray(new JsonObject { ["Name"] = "Zzyzx Acceptance Quartet" }, new JsonObject { ["Name"] = "Guest Artist" });
        album["ArtistItems"] = new JsonArray(new JsonObject { ["Name"] = "Guest Artist" });
        await recorder.SendAsync(HttpMethod.Post, $"/Items/{library.Album.Id}", album.ToJsonString());
        await recorder.SendAsync(HttpMethod.Get, $"/Items/{library.Album.Id}?userId={user}&fields=Genres");

        var movies = library.Folders["movies"].Id;
        await recorder.SendAsync(HttpMethod.Get, $"/Items/{movies}/MetadataEditor");
        await recorder.SendAsync(HttpMethod.Post, $"/Items/{movies}/ContentType?contentType=tvshows");
        await recorder.SendAsync(HttpMethod.Post, $"/Items/{series}/ContentType?contentType=movies");
        await recorder.SendAsync(HttpMethod.Get, $"/Items/{series}/MetadataEditor");
        await recorder.SendAsync(HttpMethod.Post, $"/Items/{series}/ContentType");
        await recorder.SendAsync(HttpMethod.Post, $"/Items/{Guid.Empty}/ContentType?contentType=movies");

        recorder.Verify(Suite, "flow-edit-series-and-folders");
    }
}
