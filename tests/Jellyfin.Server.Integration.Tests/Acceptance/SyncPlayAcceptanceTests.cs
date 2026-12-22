using System;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using MediaBrowser.Controller.Session;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Acceptance tests for SyncPlay over HTTP: groups, their members, the shared play queue, and the
/// play, pause, seek, buffering and ready requests that move a group between its states.
/// </summary>
/// <remarks>
/// A class of its own, so its users and sessions do not show in other recordings. The server
/// tells the members of a group what to do with messages over their web sockets; here each
/// session has a <see cref="SessionMessageLog"/> in their place, and the recording lists the
/// messages each request caused under it. Set JELLYFIN_ACCEPTANCE_RECORD=1 to (re)record.
/// </remarks>
[TestCaseOrderer(typeof(OrdinalTestCaseOrderer))]
public sealed class SyncPlayAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "SyncPlay";
    private const string Client = "Jellyfin.Server%20Integration%20Tests";
    private const long Second = 10_000_000;

    private readonly AcceptanceApplicationFactory _factory;

    public SyncPlayAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task AccessAndErrors_MatchRecording()
    {
        var library = await AcceptanceLibrary.GetAsync(_factory);
        using var admin = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, admin);
        var adminLog = Attach("69420", "admin");
        var (cy, cyId) = await SignInAsync(recorder, admin, "Cy", "syncplay-cy");
        var cyLog = Attach("syncplay-cy", "Cy");

        using var anonymous = _factory.CreateClient();
        recorder.SwitchTo(anonymous, "nobody");
        await recorder.SendAsync(HttpMethod.Get, "/SyncPlay/List");
        await recorder.SendAsync(HttpMethod.Post, "/SyncPlay/New", """{"GroupName":"Anonymous"}""");

        recorder.SwitchTo(cy, "Cy, in no group");
        await recorder.SendAsync(HttpMethod.Get, "/SyncPlay/List");
        await recorder.SendAsync(HttpMethod.Post, "/SyncPlay/Leave");
        await recorder.SendAsync(HttpMethod.Post, "/SyncPlay/Pause");
        await recorder.SendAsync(HttpMethod.Post, "/SyncPlay/SetNewQueue", Json(new { PlayingQueue = new[] { library.Movies[0].Id }, PlayingItemPosition = 0, StartPositionTicks = 0 }));
        await recorder.SendAsync(HttpMethod.Post, "/SyncPlay/Join", Json(new { GroupId = Guid.Empty }));
        recorder.NoteMessages(cyLog);
        await recorder.SendAsync(HttpMethod.Get, $"/SyncPlay/{Guid.Empty}");

        recorder.SwitchTo(admin, "administrator");
        var group = Property(await recorder.SendAsync(HttpMethod.Post, "/SyncPlay/New", """{"GroupName":"Members only"}"""), "GroupId");
        recorder.NoteMessages(adminLog);
        await recorder.SendAsync(HttpMethod.Post, "/SyncPlay/SetNewQueue", Json(new { PlayingQueue = new[] { library.Movies[0].Id }, PlayingItemPosition = 0, StartPositionTicks = 0 }));
        recorder.NoteMessages(adminLog);
        await SetPolicyAsync(recorder, cyId, p =>
        {
            p["SyncPlayAccess"] = "JoinGroups";
            p["EnableAllFolders"] = false;
            p["EnabledFolders"] = new JsonArray();
        });

        recorder.SwitchTo(cy, "Cy, who may join groups but sees no library");
        await recorder.SendAsync(HttpMethod.Post, "/SyncPlay/New", """{"GroupName":"Not allowed"}""");
        await recorder.SendAsync(HttpMethod.Get, "/SyncPlay/List");
        await recorder.SendAsync(HttpMethod.Get, $"/SyncPlay/{group}");
        await recorder.SendAsync(HttpMethod.Post, "/SyncPlay/Join", Json(new { GroupId = group }));
        recorder.NoteMessages(cyLog);
        recorder.NoteMessages(adminLog);

        recorder.SwitchTo(admin, "administrator");
        await SetPolicyAsync(recorder, cyId, p =>
        {
            p["SyncPlayAccess"] = "None";
            p["EnableAllFolders"] = true;
        });
        recorder.SwitchTo(cy, "Cy, who may not use SyncPlay");
        await recorder.SendAsync(HttpMethod.Get, "/SyncPlay/List");
        await recorder.SendAsync(HttpMethod.Post, "/SyncPlay/Join", Json(new { GroupId = group }));

        recorder.SwitchTo(admin, "administrator");
        await recorder.SendAsync(HttpMethod.Post, "/SyncPlay/Leave");
        recorder.NoteMessages(adminLog);
        await recorder.SendAsync(HttpMethod.Get, "/SyncPlay/List");

        recorder.Verify(Suite, "flow-access-and-errors");
    }

    [Fact]
    public async Task GroupPlayback_MatchesRecording()
    {
        var library = await AcceptanceLibrary.GetAsync(_factory);
        using var admin = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, admin);
        var adminLog = Attach("69420", "admin");
        var (guest, _) = await SignInAsync(recorder, admin, "Guest", "syncplay-guest");
        var guestLog = Attach("syncplay-guest", "Guest");
        var movies = library.Movies.Select(m => m.Id).ToArray();

        async Task Send(HttpClient client, string who, string url, object? body = null)
        {
            recorder.SwitchTo(client, who);
            await recorder.SendAsync(HttpMethod.Post, url, body is null ? null : Json(body));
            recorder.NoteMessages(adminLog);
            recorder.NoteMessages(guestLog);
        }

        Task Ready(HttpClient client, string who, long ticks, Guid item, bool playing = false)
            => Send(client, who, "/SyncPlay/Ready", new { When = DateTime.UtcNow, PositionTicks = ticks, IsPlaying = playing, PlaylistItemId = item });

        Task Buffering(HttpClient client, string who, long ticks, Guid item, bool playing = true)
            => Send(client, who, "/SyncPlay/Buffering", new { When = DateTime.UtcNow, PositionTicks = ticks, IsPlaying = playing, PlaylistItemId = item });

        recorder.SwitchTo(admin, "admin");
        await recorder.SendAsync(HttpMethod.Get, "/SyncPlay/List");
        var group = Property(await recorder.SendAsync(HttpMethod.Post, "/SyncPlay/New", Json(new { GroupName = "  Movie night  " })), "GroupId");
        recorder.NoteMessages(adminLog);
        await recorder.SendAsync(HttpMethod.Get, "/SyncPlay/List");
        await recorder.SendAsync(HttpMethod.Get, $"/SyncPlay/{group}");

        recorder.SwitchTo(guest, "Guest");
        await recorder.SendAsync(HttpMethod.Get, "/SyncPlay/List");
        await Send(guest, "Guest", "/SyncPlay/Join", new { GroupId = group });
        await recorder.SendAsync(HttpMethod.Get, $"/SyncPlay/{group}");

        recorder.Note("-- a queue of three movies, starting at the second, 30 s in; both get ready and play");
        await Send(admin, "admin", "/SyncPlay/SetNewQueue", new { PlayingQueue = movies[..3], PlayingItemPosition = 1, StartPositionTicks = 30 * Second });
        var playing = adminLog.Playing;
        await Ready(admin, "admin", 30 * Second, playing);
        await Ready(guest, "Guest", 30 * Second, playing);
        await Send(admin, "admin", "/SyncPlay/Unpause");
        await Send(admin, "admin", "/SyncPlay/Ping", new { Ping = 120 });

        recorder.Note("-- the guest buffers and recovers");
        await Buffering(guest, "Guest", 30 * Second, playing);
        await Ready(guest, "Guest", 30 * Second, playing);

        recorder.Note("-- a seek while playing, then both ready again");
        await Send(guest, "Guest", "/SyncPlay/Seek", new { PositionTicks = 60 * Second });
        await Ready(admin, "admin", 60 * Second, playing);
        await Ready(guest, "Guest", 60 * Second, playing);

        recorder.Note("-- pause, and a ready for an item that is not playing");
        await Send(admin, "admin", "/SyncPlay/Pause");
        await Ready(guest, "Guest", 60 * Second, adminLog.Playlist[0]);
        await Buffering(guest, "Guest", 60 * Second, playing, playing: false);
        await Ready(guest, "Guest", 60 * Second, playing);
        await Send(admin, "admin", "/SyncPlay/Seek", new { PositionTicks = 90 * Second });
        await Ready(admin, "admin", 90 * Second, playing);
        await Ready(guest, "Guest", 90 * Second, playing);

        recorder.Note("-- the guest stops waiting for others; the queue changes");
        await Send(guest, "Guest", "/SyncPlay/SetIgnoreWait", new { IgnoreWait = true });
        await Buffering(guest, "Guest", 90 * Second, playing, playing: false);
        await Send(guest, "Guest", "/SyncPlay/Queue", new { ItemIds = new[] { movies[3] }, Mode = "Queue" });
        await Send(admin, "admin", "/SyncPlay/Queue", new { ItemIds = new[] { movies[4] }, Mode = "QueueNext" });
        await Send(admin, "admin", "/SyncPlay/MovePlaylistItem", new { PlaylistItemId = adminLog.Playlist[0], NewIndex = 4 });
        await Send(admin, "admin", "/SyncPlay/SetRepeatMode", new { Mode = "RepeatAll" });
        await Send(admin, "admin", "/SyncPlay/SetRepeatMode", new { Mode = "RepeatOne" });
        await Send(admin, "admin", "/SyncPlay/SetRepeatMode", new { Mode = "RepeatNone" });
        await Send(admin, "admin", "/SyncPlay/SetShuffleMode", new { Mode = "Shuffle" });
        await Send(admin, "admin", "/SyncPlay/SetShuffleMode", new { Mode = "Sorted" });

        recorder.Note("-- next, previous and a chosen item");
        await Send(admin, "admin", "/SyncPlay/NextItem", new { PlaylistItemId = adminLog.Playing });
        await Send(admin, "admin", "/SyncPlay/NextItem", new { PlaylistItemId = Guid.Empty });
        await Send(admin, "admin", "/SyncPlay/PreviousItem", new { PlaylistItemId = adminLog.Playing });
        await Send(guest, "Guest", "/SyncPlay/SetPlaylistItem", new { PlaylistItemId = adminLog.Playlist[3] });
        await Ready(admin, "admin", 0, adminLog.Playing);
        await Send(guest, "Guest", "/SyncPlay/SetIgnoreWait", new { IgnoreWait = false });
        await Ready(guest, "Guest", 0, adminLog.Playing);
        await Send(admin, "admin", "/SyncPlay/Unpause");

        recorder.Note("-- items leave the queue, playback stops, the queue empties");
        await Send(admin, "admin", "/SyncPlay/RemoveFromPlaylist", new { PlaylistItemIds = new[] { adminLog.Playlist[0] }, ClearPlaylist = false, ClearPlayingItem = false });
        await Send(admin, "admin", "/SyncPlay/Stop");
        await Send(admin, "admin", "/SyncPlay/Unpause");
        await Send(admin, "admin", "/SyncPlay/RemoveFromPlaylist", new { PlaylistItemIds = Array.Empty<Guid>(), ClearPlaylist = true, ClearPlayingItem = true });
        await Send(admin, "admin", "/SyncPlay/Unpause");

        recorder.Note("-- the guest leaves; the admin opens a second group, which leaves the first");
        await Send(guest, "Guest", "/SyncPlay/Leave");
        await Send(admin, "admin", "/SyncPlay/New", new { GroupName = "Second" });
        recorder.SwitchTo(guest, "Guest");
        await recorder.SendAsync(HttpMethod.Get, "/SyncPlay/List");
        await Send(admin, "admin", "/SyncPlay/Leave");
        recorder.SwitchTo(admin, "admin");
        await recorder.SendAsync(HttpMethod.Get, "/SyncPlay/List");

        recorder.Verify(Suite, "flow-group-playback");
    }

    private static string Json(object value) => JsonSerializer.Serialize(value);

    private static string Property(string json, string name)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.GetProperty(name).ToString();
    }

    /// <summary>
    /// Puts a <see cref="SessionMessageLog"/> on the session of a device, in place of its web
    /// socket.
    /// </summary>
    private SessionMessageLog Attach(string deviceId, string name)
    {
        var session = _factory.Services.GetRequiredService<ISessionManager>().Sessions.First(s => s.DeviceId == deviceId);
        var log = new SessionMessageLog(name);
        session.AddController(log);
        return log;
    }

    /// <summary>
    /// Creates a user and signs them in from a device of their own, so they get a session apart
    /// from the administrator's.
    /// </summary>
    private async Task<(HttpClient Client, string UserId)> SignInAsync(HttpRecorder recorder, HttpClient admin, string name, string deviceId)
    {
        recorder.SwitchTo(admin, "administrator");
        var userId = Property(await recorder.SendAsync(HttpMethod.Post, "/Users/New", Json(new { Name = name, Password = name + "-secret" })), "Id");
        var header = $"MediaBrowser Client=\"{Client}\", DeviceId=\"{deviceId}\", Device=\"{name}%27s%20phone\", Version=\"10.8.0\"";
        using var anonymous = _factory.CreateClient();
        anonymous.DefaultRequestHeaders.Add(AuthHelper.AuthHeaderName, header);
        using var response = await anonymous.PostAsync(
            "/Users/AuthenticateByName",
            new StringContent(Json(new { Username = name, Pw = name + "-secret" }), System.Text.Encoding.UTF8, "application/json"),
            TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        var token = Property(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), "AccessToken");
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(AuthHelper.AuthHeaderName, header + $", Token={token}");
        return (client, userId);
    }

    private async Task SetPolicyAsync(HttpRecorder recorder, string userId, Action<JsonObject> change)
    {
        var user = JsonNode.Parse(await recorder.SendAsync(HttpMethod.Get, $"/Users/{userId}"))!;
        var policy = user["Policy"]!.AsObject();
        change(policy);
        await recorder.SendAsync(HttpMethod.Post, $"/Users/{userId}/Policy", policy.ToJsonString());
    }
}
