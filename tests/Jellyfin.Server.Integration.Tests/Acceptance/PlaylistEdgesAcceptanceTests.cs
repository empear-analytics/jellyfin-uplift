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
/// The edges of the playlist routes: each route for a playlist that does not exist; a user the
/// playlist is shared with, without the right to edit, who reads their own permissions and tries to
/// change the playlist, its users and its items; a user it is not shared with; the owner removing a
/// user it was never shared with; and an API key removing entries, from a playlist that exists and
/// from one that does not. Recorded: each request and response.
/// </summary>
/// <remarks>
/// The API key is made and read without the recorder, so that the key is not recorded. The users
/// log in without the recorder, so that their tokens are not recorded.
/// </remarks>
public sealed class PlaylistEdgesAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "PlaylistEdges";

    private readonly AcceptanceApplicationFactory _factory;

    public PlaylistEdgesAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task PlaylistEdges_MatchRecording()
    {
        var library = await AcceptanceLibrary.GetAsync(_factory);
        using var admin = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, admin);
        var token = TestContext.Current.CancellationToken;
        var adminId = library.UserId.ToString("N");
        var nobody = "0badc0de00004000800000000000beef";
        var movie = library.Movies[0].Id.ToString("N");
        var other = library.Movies[1].Id.ToString("N");

        recorder.Note("-- the users and the playlist");
        var viewerId = await NewUserAsync(recorder, "Playlist Viewer");
        var strangerId = await NewUserAsync(recorder, "Playlist Stranger");
        var created = JsonNode.Parse(await recorder.SendAsync(
            HttpMethod.Post,
            "/Playlists",
            JsonSerializer.Serialize(new { Name = "Edge List", Ids = new[] { movie, other }, UserId = adminId, MediaType = "Video", IsPublic = false, Users = new[] { new { UserId = viewerId, CanEdit = false } } })))!;
        var playlist = created["Id"]!.GetValue<string>();
        var entries = JsonNode.Parse(await admin.GetStringAsync($"/Playlists/{playlist}/Items?userId={adminId}", token))!["Items"]!.AsArray();
        var entry = entries[0]!["PlaylistItemId"]!.GetValue<string>();

        recorder.Note("-- a playlist that does not exist");
        await recorder.SendAsync(HttpMethod.Post, $"/Playlists/{nobody}", JsonSerializer.Serialize(new { Name = "Renamed" }));
        await recorder.SendAsync(HttpMethod.Get, $"/Playlists/{nobody}/Users");
        await recorder.SendAsync(HttpMethod.Get, $"/Playlists/{nobody}/Users/{viewerId}");
        await recorder.SendAsync(HttpMethod.Post, $"/Playlists/{nobody}/Users/{viewerId}", JsonSerializer.Serialize(new { CanEdit = true }));
        await recorder.SendAsync(HttpMethod.Delete, $"/Playlists/{nobody}/Users/{viewerId}");
        await recorder.SendAsync(HttpMethod.Post, $"/Playlists/{nobody}/Items/{entry}/Move/0");
        await recorder.SendAsync(HttpMethod.Delete, $"/Playlists/{nobody}/Items?entryIds={entry}");
        await recorder.SendAsync(HttpMethod.Get, $"/Playlists/{nobody}/Items?userId={adminId}");

        recorder.Note("-- the owner removes a user it was never shared with");
        await recorder.SendAsync(HttpMethod.Delete, $"/Playlists/{playlist}/Users/{strangerId}");
        await recorder.SendAsync(HttpMethod.Get, $"/Playlists/{playlist}/Users/{strangerId}");

        recorder.Note("-- a user it is shared with, without the right to edit");
        using (var viewer = await LoginAsync("Playlist Viewer"))
        {
            recorder.SwitchTo(viewer, "Playlist Viewer");
            await recorder.SendAsync(HttpMethod.Get, $"/Playlists/{playlist}/Users/{viewerId}");
            await recorder.SendAsync(HttpMethod.Get, $"/Playlists/{playlist}/Users/{adminId}");
            await recorder.SendAsync(HttpMethod.Post, $"/Playlists/{playlist}", JsonSerializer.Serialize(new { Name = "Taken Over" }));
            await recorder.SendAsync(HttpMethod.Post, $"/Playlists/{playlist}/Users/{viewerId}", JsonSerializer.Serialize(new { CanEdit = true }));
            await recorder.SendAsync(HttpMethod.Delete, $"/Playlists/{playlist}/Users/{viewerId}");
            await recorder.SendAsync(HttpMethod.Post, $"/Playlists/{playlist}/Items/{entry}/Move/1");
            await recorder.SendAsync(HttpMethod.Delete, $"/Playlists/{playlist}/Items?entryIds={entry}");
            await recorder.SendAsync(HttpMethod.Get, $"/Playlists/{playlist}/Items?userId={viewerId}&fields=SortName&enableImages=false&enableUserData=false");
        }

        recorder.Note("-- a user it is not shared with");
        using (var stranger = await LoginAsync("Playlist Stranger"))
        {
            recorder.SwitchTo(stranger, "Playlist Stranger");
            await recorder.SendAsync(HttpMethod.Get, $"/Playlists/{playlist}");
            await recorder.SendAsync(HttpMethod.Get, $"/Playlists/{playlist}/Users/{strangerId}");
            await recorder.SendAsync(HttpMethod.Get, $"/Playlists/{playlist}/Items?userId={strangerId}&fields=SortName&enableImages=false&enableUserData=false");
            await recorder.SendAsync(HttpMethod.Post, $"/Playlists/{playlist}/Items?ids={movie}");
        }

        recorder.SwitchTo(admin, "administrator");

        recorder.Note("-- an API key removes entries");
        using (var made = await admin.PostAsync(new Uri("/Auth/Keys?app=PlaylistEdges", UriKind.Relative), null, token))
        {
            recorder.Note($"key made: {(int)made.StatusCode}");
        }

        var key = JsonNode.Parse(await admin.GetStringAsync("/Auth/Keys", token))!["Items"]!.AsArray()
            .Single(k => k!["AppName"]!.GetValue<string>() == "PlaylistEdges")!["AccessToken"]!.GetValue<string>();
        using (var keyed = _factory.CreateClient())
        {
            keyed.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", $"MediaBrowser Token=\"{key}\"");
            recorder.SwitchTo(keyed, "API key");
            await recorder.SendAsync(HttpMethod.Delete, $"/Playlists/{nobody}/Items?entryIds={entry}");
            await recorder.SendAsync(HttpMethod.Delete, $"/Playlists/{playlist}/Items?entryIds={entry}");
            recorder.SwitchTo(admin, "administrator");
        }

        await recorder.SendAsync(HttpMethod.Get, $"/Playlists/{playlist}/Items?userId={adminId}&fields=SortName&enableImages=false&enableUserData=false");
        await recorder.SendAsync(HttpMethod.Delete, $"/Items/{playlist}");

        recorder.Verify(Suite, "flow-playlist-edges");
    }

    private static async Task<string> NewUserAsync(HttpRecorder recorder, string name)
    {
        var made = JsonNode.Parse(await recorder.SendAsync(HttpMethod.Post, "/Users/New", JsonSerializer.Serialize(new { Name = name, Password = "edge-secret" })))!;
        return made["Id"]!.GetValue<string>();
    }

    private async Task<HttpClient> LoginAsync(string name)
    {
        var token = TestContext.Current.CancellationToken;
        var header = $"MediaBrowser Client=\"Jellyfin Acceptance\", DeviceId=\"playlist-edges-{name.Length}\", Device=\"{name}\", Version=\"10.8.0\"";
        using var anonymous = _factory.CreateClient();
        anonymous.DefaultRequestHeaders.Add(AuthHelper.AuthHeaderName, header);
        using var content = new StringContent(JsonSerializer.Serialize(new { Username = name, Pw = "edge-secret" }), Encoding.UTF8, "application/json");
        using var login = await anonymous.PostAsync(new Uri("/Users/AuthenticateByName", UriKind.Relative), content, token);
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(AuthHelper.AuthHeaderName, header + $", Token={JsonNode.Parse(await login.Content.ReadAsStringAsync(token))!["AccessToken"]}");
        return client;
    }
}
