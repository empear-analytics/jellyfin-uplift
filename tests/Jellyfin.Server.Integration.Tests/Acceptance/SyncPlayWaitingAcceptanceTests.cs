using System;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using MediaBrowser.Controller.Session;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Acceptance tests for a SyncPlay group while it waits for its members to be ready: the
/// requests that arrive in that state (play, pause, seek, stop, queue changes, members joining
/// and leaving) and how the group leaves it.
/// </summary>
/// <remarks>
/// A class of its own, apart from <see cref="SyncPlayAcceptanceTests"/>, so its users and
/// sessions do not show in other recordings. Each session has a <see cref="SessionMessageLog"/>
/// in place of its web socket. Set JELLYFIN_ACCEPTANCE_RECORD=1 to (re)record.
/// </remarks>
[TestCaseOrderer(typeof(OrdinalTestCaseOrderer))]
public sealed class SyncPlayWaitingAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "SyncPlay";
    private const string Client = "Jellyfin.Server%20Integration%20Tests";
    private const long Second = 10_000_000;

    private readonly AcceptanceApplicationFactory _factory;

    public SyncPlayWaitingAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task WaitingGroup_MatchesRecording()
    {
        var library = await AcceptanceLibrary.GetAsync(_factory);
        using var admin = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, admin);
        var adminLog = Attach("69420", "admin");
        var (guest, _) = await SignInAsync(recorder, admin, "Wanda", "syncplay-wanda");
        var guestLog = Attach("syncplay-wanda", "Wanda");
        var (late, _) = await SignInAsync(recorder, admin, "Lou", "syncplay-lou");
        var lateLog = Attach("syncplay-lou", "Lou");
        var movies = library.Movies.Select(m => m.Id).ToArray();

        async Task Send(HttpClient client, string who, string url, object? body = null)
        {
            recorder.SwitchTo(client, who);
            await recorder.SendAsync(HttpMethod.Post, url, body is null ? null : Json(body));
            recorder.NoteMessages(adminLog);
            recorder.NoteMessages(guestLog);
            recorder.NoteMessages(lateLog);
        }

        Task Ready(HttpClient client, string who, long ticks, Guid item, bool playing = false)
            => Send(client, who, "/SyncPlay/Ready", new { When = DateTime.UtcNow, PositionTicks = ticks, IsPlaying = playing, PlaylistItemId = item });

        Task Buffering(HttpClient client, string who, long ticks, Guid item, bool playing = true)
            => Send(client, who, "/SyncPlay/Buffering", new { When = DateTime.UtcNow, PositionTicks = ticks, IsPlaying = playing, PlaylistItemId = item });

        recorder.SwitchTo(admin, "admin");
        var group = Property(await recorder.SendAsync(HttpMethod.Post, "/SyncPlay/New", Json(new { GroupName = "Waiting room" })), "GroupId");
        recorder.NoteMessages(adminLog);
        await Send(guest, "Wanda", "/SyncPlay/Join", new { GroupId = group });

        recorder.Note("-- a new queue: the group waits for both; requests while nobody is ready");
        await Send(admin, "admin", "/SyncPlay/SetNewQueue", new { PlayingQueue = movies[..3], PlayingItemPosition = 0, StartPositionTicks = 0 });
        var playing = adminLog.Playing;
        await Send(admin, "admin", "/SyncPlay/Unpause");
        await Send(guest, "Wanda", "/SyncPlay/Pause");
        await Send(admin, "admin", "/SyncPlay/Unpause");
        await Send(admin, "admin", "/SyncPlay/Seek", new { PositionTicks = 10 * Second });
        await Buffering(guest, "Wanda", 10 * Second, adminLog.Playlist[1]);
        await Send(admin, "admin", "/SyncPlay/Ping", new { Ping = 50 });

        recorder.Note("-- a member joins and one buffers while the group waits");
        await Send(late, "Lou", "/SyncPlay/Join", new { GroupId = group });
        await Buffering(late, "Lou", 10 * Second, playing);
        await Ready(admin, "admin", 10 * Second, playing);
        await Ready(guest, "Wanda", 10 * Second, playing);

        recorder.Note("-- the member still buffering leaves; the others go on");
        await Send(late, "Lou", "/SyncPlay/Leave");

        recorder.Note("-- while playing, one buffers; queue changes while the group waits for it");
        await Buffering(guest, "Wanda", 20 * Second, playing, playing: true);
        await Send(admin, "admin", "/SyncPlay/Queue", new { ItemIds = new[] { movies[3] }, Mode = "Queue" });
        await Send(admin, "admin", "/SyncPlay/SetRepeatMode", new { Mode = "RepeatAll" });
        await Send(admin, "admin", "/SyncPlay/SetShuffleMode", new { Mode = "Sorted" });
        await Send(admin, "admin", "/SyncPlay/MovePlaylistItem", new { PlaylistItemId = adminLog.Playlist[3], NewIndex = 1 });
        await Send(admin, "admin", "/SyncPlay/SetIgnoreWait", new { IgnoreWait = true });
        await Send(admin, "admin", "/SyncPlay/SetIgnoreWait", new { IgnoreWait = false });
        await Ready(guest, "Wanda", 20 * Second, playing, playing: true);
        await Ready(admin, "admin", 20 * Second, playing, playing: true);

        recorder.Note("-- next, previous and a chosen item while waiting");
        await Send(admin, "admin", "/SyncPlay/NextItem", new { PlaylistItemId = adminLog.Playing });
        await Send(guest, "Wanda", "/SyncPlay/PreviousItem", new { PlaylistItemId = adminLog.Playing });
        await Send(admin, "admin", "/SyncPlay/SetPlaylistItem", new { PlaylistItemId = adminLog.Playlist[2] });
        await Send(admin, "admin", "/SyncPlay/RemoveFromPlaylist", new { PlaylistItemIds = new[] { adminLog.Playlist[0] }, ClearPlaylist = false, ClearPlayingItem = false });

        recorder.Note("-- stop while waiting; a new queue; the playing item removed while waiting");
        await Send(guest, "Wanda", "/SyncPlay/Stop");
        await Send(admin, "admin", "/SyncPlay/SetNewQueue", new { PlayingQueue = movies[..2], PlayingItemPosition = 1, StartPositionTicks = 5 * Second });
        await Send(admin, "admin", "/SyncPlay/RemoveFromPlaylist", new { PlaylistItemIds = Array.Empty<Guid>(), ClearPlaylist = true, ClearPlayingItem = true });
        await Send(admin, "admin", "/SyncPlay/SetNewQueue", new { PlayingQueue = movies[2..4], PlayingItemPosition = 0, StartPositionTicks = 0 });
        await Ready(admin, "admin", 0, adminLog.Playing, playing: true);
        await Ready(guest, "Wanda", 0, adminLog.Playing, playing: true);

        recorder.Note("-- everyone leaves");
        await Send(guest, "Wanda", "/SyncPlay/Leave");
        await Send(admin, "admin", "/SyncPlay/Leave");
        recorder.SwitchTo(admin, "admin");
        await recorder.SendAsync(HttpMethod.Get, "/SyncPlay/List");

        recorder.Verify(Suite, "flow-waiting-group");
    }

    private static string Json(object value) => JsonSerializer.Serialize(value);

    private static string Property(string json, string name)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.GetProperty(name).ToString();
    }

    private SessionMessageLog Attach(string deviceId, string name)
    {
        var session = _factory.Services.GetRequiredService<ISessionManager>().Sessions.First(s => s.DeviceId == deviceId);
        var log = new SessionMessageLog(name);
        session.AddController(log);
        return log;
    }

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
}
