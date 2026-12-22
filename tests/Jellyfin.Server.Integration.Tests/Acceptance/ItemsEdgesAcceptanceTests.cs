using System;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// The edges of the item lists and of a user's data on an item: a user that does not exist; an API
/// key without a user, at the root and recursively; the playlists folder; the user's root listed
/// plainly; ids and a search term, with a start index and a limit; subtitle languages with and
/// without subtitles; artists and studios that do not exist; albums by artist; a user whose
/// libraries are restricted, asking for another library, and whose tags are restricted; the items
/// to resume for a user that does not exist, with a library left out of the latest items, and
/// without the item playing in a session; and reading and saving a user's data on an item by a user
/// that does not exist, for an item that does not exist, for another user, and by the old routes.
/// Recorded: each request and response.
/// </summary>
/// <remarks>
/// The API key is made and read without the recorder, so that the key is not recorded. No
/// collection is made: the first one adds a library, which starts a scan in the background.
/// </remarks>
public sealed class ItemsEdgesAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "ItemsEdges";
    private const string Header = "MediaBrowser Client=\"Jellyfin Acceptance\", DeviceId=\"items-edges\", Device=\"Edge User\", Version=\"10.8.0\"";

    private readonly AcceptanceApplicationFactory _factory;

    public ItemsEdgesAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ItemsEdges_MatchRecording()
    {
        var library = await AcceptanceLibrary.GetAsync(_factory);
        using var admin = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, admin);
        var token = TestContext.Current.CancellationToken;
        var adminId = library.UserId.ToString("N");
        var nobody = "0badc0de00004000800000000000beef";
        var movie = library.Movies[0].Id.ToString("N");
        var resumed = library.Movies[1].Id.ToString("N");
        const string Few = "fields=SortName&enableImages=false&enableUserData=false";

        recorder.Note("-- a user that does not exist");
        await recorder.SendAsync(HttpMethod.Get, $"/Items?userId={nobody}");

        recorder.Note("-- an API key without a user");
        using (var made = await admin.PostAsync(new Uri("/Auth/Keys?app=ItemsEdges", UriKind.Relative), null, token))
        {
            recorder.Note($"key made: {(int)made.StatusCode}");
        }

        var key = JsonNode.Parse(await admin.GetStringAsync("/Auth/Keys", token))!["Items"]!.AsArray()
            .Single(k => k!["AppName"]!.GetValue<string>() == "ItemsEdges")!["AccessToken"]!.GetValue<string>();
        using (var keyed = _factory.CreateClient())
        {
            keyed.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", $"MediaBrowser Token=\"{key}\"");
            recorder.SwitchTo(keyed, "API key");
            await recorder.SendAsync(HttpMethod.Get, $"/Items?{Few}");
            await recorder.SendAsync(HttpMethod.Get, $"/Items?recursive=true&includeItemTypes=MusicAlbum&{Few}");
            recorder.SwitchTo(admin, "administrator");
        }

        recorder.Note("-- the playlists folder and the user's root");
        await recorder.SendAsync(HttpMethod.Post, "/Playlists", JsonSerializer.Serialize(new { Name = "Edge Mix", Ids = new[] { movie }, UserId = adminId, MediaType = "Video" }));
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
        var views = JsonNode.Parse(await admin.GetStringAsync($"/UserViews?userId={adminId}", token))!["Items"]!.AsArray();
        var playlists = views.FirstOrDefault(v => v!["CollectionType"]?.GetValue<string>() == "playlists")?["Id"]?.GetValue<string>();
        recorder.Note($"the user's views have a playlists folder: {playlists is not null}");
        if (playlists is not null)
        {
            await recorder.SendAsync(HttpMethod.Get, $"/Items?userId={adminId}&parentId={playlists}&{Few}");
        }

        await recorder.SendAsync(HttpMethod.Get, $"/Items?userId={adminId}&{Few}");

        recorder.Note("-- ids, a search term, subtitles, artists and studios");
        await recorder.SendAsync(HttpMethod.Get, $"/Items?userId={adminId}&ids={movie},{resumed}&{Few}");
        await recorder.SendAsync(HttpMethod.Get, $"/Items?userId={adminId}&recursive=true&searchTerm=Movie&startIndex=1&limit=2&{Few}");
        await recorder.SendAsync(HttpMethod.Get, $"/Items?userId={adminId}&recursive=true&searchTerm=Movie&{Few}");
        await recorder.SendAsync(HttpMethod.Get, $"/Items?userId={adminId}&recursive=true&includeItemTypes=Movie&hasSubtitles=true&subtitleLanguages=eng&{Few}");
        await recorder.SendAsync(HttpMethod.Get, $"/Items?userId={adminId}&recursive=true&includeItemTypes=Movie&hasSubtitles=false&subtitleLanguages=eng&{Few}");
        await recorder.SendAsync(HttpMethod.Get, $"/Items?userId={adminId}&recursive=true&artists=Nobody%20We%20Know&{Few}");
        await recorder.SendAsync(HttpMethod.Get, $"/Items?userId={adminId}&recursive=true&studios=Nowhere%20Studio&{Few}");
        await recorder.SendAsync(HttpMethod.Get, $"/Items?userId={adminId}&recursive=true&includeItemTypes=MusicAlbum&artists=Zzyzx%20Acceptance%20Quartet&{Few}");

        recorder.Note("-- a user whose libraries and tags are restricted");
        var edgeId = JsonNode.Parse(await recorder.SendAsync(HttpMethod.Post, "/Users/New", JsonSerializer.Serialize(new { Name = "Edge User", Password = "edge-secret" })))!["Id"]!.GetValue<string>();
        var policy = JsonNode.Parse(await admin.GetStringAsync($"/Users/{edgeId}", token))!["Policy"]!.AsObject();
        policy["EnableAllFolders"] = false;
        policy["EnabledFolders"] = new JsonArray(library.Folders["music"].Id.ToString("N"));
        policy["AllowedTags"] = new JsonArray("Acceptance Tag");
        await recorder.SendAsync(HttpMethod.Post, $"/Users/{edgeId}/Policy", policy.ToJsonString());
        using var edge = _factory.CreateClient();
        using (var anonymous = _factory.CreateClient())
        {
            anonymous.DefaultRequestHeaders.Add(AuthHelper.AuthHeaderName, Header);
            using var content = new StringContent(JsonSerializer.Serialize(new { Username = "Edge User", Pw = "edge-secret" }), Encoding.UTF8, "application/json");
            using var login = await anonymous.PostAsync(new Uri("/Users/AuthenticateByName", UriKind.Relative), content, token);
            edge.DefaultRequestHeaders.Add(AuthHelper.AuthHeaderName, Header + $", Token={JsonNode.Parse(await login.Content.ReadAsStringAsync(token))!["AccessToken"]}");
        }

        recorder.SwitchTo(edge, "Edge User");
        await recorder.SendAsync(HttpMethod.Get, $"/Items?userId={edgeId}&parentId={library.Folders["movies"].Id:N}&{Few}");
        await recorder.SendAsync(HttpMethod.Get, $"/Items?userId={edgeId}&recursive=true&includeItemTypes=MusicAlbum&{Few}");
        await recorder.SendAsync(HttpMethod.Get, $"/UserItems/{movie}/UserData?userId={adminId}");
        await recorder.SendAsync(HttpMethod.Post, $"/UserItems/{movie}/UserData?userId={adminId}", JsonSerializer.Serialize(new { IsFavorite = true }));
        recorder.SwitchTo(admin, "administrator");

        recorder.Note("-- a user's data on an item");
        await recorder.SendAsync(HttpMethod.Get, $"/UserItems/{movie}/UserData?userId={nobody}");
        await recorder.SendAsync(HttpMethod.Get, $"/UserItems/{nobody}/UserData?userId={adminId}");
        await recorder.SendAsync(HttpMethod.Post, $"/UserItems/{movie}/UserData?userId={nobody}", JsonSerializer.Serialize(new { IsFavorite = true }));
        await recorder.SendAsync(HttpMethod.Post, $"/UserItems/{nobody}/UserData?userId={adminId}", JsonSerializer.Serialize(new { IsFavorite = true }));
        await recorder.SendAsync(HttpMethod.Post, $"/Users/{adminId}/Items/{movie}/UserData", JsonSerializer.Serialize(new { IsFavorite = true, Rating = 7.5 }));
        await recorder.SendAsync(HttpMethod.Get, $"/Users/{adminId}/Items/{movie}/UserData");
        await recorder.SendAsync(HttpMethod.Post, $"/UserItems/{resumed}/UserData?userId={adminId}", JsonSerializer.Serialize(new { PlaybackPositionTicks = 600_000_000L }));

        recorder.Note("-- the items to resume");
        await recorder.SendAsync(HttpMethod.Get, $"/UserItems/Resume?userId={nobody}");
        await recorder.SendAsync(HttpMethod.Get, $"/UserItems/Resume?userId={adminId}&{Few}");
        var configuration = JsonNode.Parse(await admin.GetStringAsync($"/Users/{adminId}", token))!["Configuration"]!.AsObject();
        var original = configuration.ToJsonString();
        configuration["LatestItemsExcludes"] = new JsonArray(library.Folders["tvshows"].Id.ToString("N"));
        await recorder.SendAsync(HttpMethod.Post, $"/Users/{adminId}/Configuration", configuration.ToJsonString());
        await recorder.SendAsync(HttpMethod.Get, $"/UserItems/Resume?userId={adminId}&{Few}");
        await recorder.SendAsync(HttpMethod.Post, $"/Users/{adminId}/Configuration", original);

        await recorder.SendAsync(HttpMethod.Post, "/Sessions/Playing", JsonSerializer.Serialize(new { ItemId = resumed, PositionTicks = 600_000_000L, CanSeek = true }));
        await recorder.SendAsync(HttpMethod.Get, $"/UserItems/Resume?userId={adminId}&excludeActiveSessions=true&{Few}");
        await recorder.SendAsync(HttpMethod.Get, $"/UserItems/Resume?userId={adminId}&excludeActiveSessions=false&{Few}");
        await recorder.SendAsync(HttpMethod.Post, "/Sessions/Playing/Stopped", JsonSerializer.Serialize(new { ItemId = resumed, PositionTicks = 600_000_000L }));

        recorder.Verify(Suite, "flow-items-edges");
    }
}
