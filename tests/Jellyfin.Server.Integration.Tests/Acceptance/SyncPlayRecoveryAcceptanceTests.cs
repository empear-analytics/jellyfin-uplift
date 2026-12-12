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
/// Acceptance tests for a SyncPlay group that waits after it was paused or playing: members
/// reporting the wrong item, the wrong position or a clock that is off, a member recovering
/// from buffering behind the group or resuming late, members joining, leaving and no longer
/// waited for, and queue changes the group cannot make while it waits.
/// </summary>
/// <remarks>
/// The members report a ping of five seconds, so the group starts playing ten seconds after it
/// is told to; a member that buffers within that time finds the group's position unchanged,
/// which keeps the positions exact. A class of its own, apart from
/// <see cref="SyncPlayAcceptanceTests"/>, so its users and
/// sessions do not show in other recordings. Each session has a <see cref="SessionMessageLog"/>
/// in place of its web socket. Set JELLYFIN_ACCEPTANCE_RECORD=1 to (re)record.
/// </remarks>
[TestCaseOrderer(typeof(OrdinalTestCaseOrderer))]
public sealed class SyncPlayRecoveryAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "SyncPlay";
    private const string Client = "Jellyfin.Server%20Integration%20Tests";
    private const long Second = 10_000_000;

    private readonly AcceptanceApplicationFactory _factory;

    public SyncPlayRecoveryAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task RecoveringGroup_MatchesRecording()
    {
        var library = await AcceptanceLibrary.GetAsync(_factory);
        using var admin = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, admin);
        var adminLog = Attach("69420", "admin");
        var (guest, _) = await SignInAsync(recorder, admin, "Vera", "syncplay-vera");
        var guestLog = Attach("syncplay-vera", "Vera");
        var (late, _) = await SignInAsync(recorder, admin, "Ned", "syncplay-ned");
        var lateLog = Attach("syncplay-ned", "Ned");
        var movies = library.Movies.Select(m => m.Id).ToArray();

        async Task Send(HttpClient client, string who, string url, object? body = null)
        {
            recorder.SwitchTo(client, who);
            await recorder.SendAsync(HttpMethod.Post, url, body is null ? null : Json(body));
            recorder.NoteMessages(adminLog);
            recorder.NoteMessages(guestLog);
            recorder.NoteMessages(lateLog);
        }

        Task Ready(HttpClient client, string who, long ticks, Guid item, bool playing = false, DateTime? when = null)
            => Send(client, who, "/SyncPlay/Ready", new { When = when ?? DateTime.UtcNow, PositionTicks = ticks, IsPlaying = playing, PlaylistItemId = item });

        Task Buffering(HttpClient client, string who, long ticks, Guid item, bool playing)
            => Send(client, who, "/SyncPlay/Buffering", new { When = DateTime.UtcNow, PositionTicks = ticks, IsPlaying = playing, PlaylistItemId = item });

        recorder.SwitchTo(admin, "admin");
        var group = Property(await recorder.SendAsync(HttpMethod.Post, "/SyncPlay/New", Json(new { GroupName = "Recovery room" })), "GroupId");
        recorder.NoteMessages(adminLog);
        await Send(guest, "Vera", "/SyncPlay/Join", new { GroupId = group });
        await Send(admin, "admin", "/SyncPlay/Ping", new { Ping = 5000 });
        await Send(guest, "Vera", "/SyncPlay/Ping", new { Ping = 5000 });

        recorder.Note("-- a paused group; a member buffers and reports the wrong item, then the wrong position");
        await Send(admin, "admin", "/SyncPlay/SetNewQueue", new { PlayingQueue = movies[..3], PlayingItemPosition = 0, StartPositionTicks = 0 });
        var playing = adminLog.Playing;
        await Ready(admin, "admin", 0, playing);
        await Ready(guest, "Vera", 0, playing);
        await Buffering(guest, "Vera", 0, playing, playing: false);
        await Ready(guest, "Vera", 0, adminLog.Playlist[1]);
        await Ready(guest, "Vera", 30 * Second, playing);
        await Ready(guest, "Vera", 0, playing);

        recorder.Note("-- a member joins the paused group and leaves; it joins again and is no longer waited for");
        await Send(late, "Ned", "/SyncPlay/Join", new { GroupId = group });
        await Send(late, "Ned", "/SyncPlay/Leave");
        await Send(late, "Ned", "/SyncPlay/Join", new { GroupId = group });
        await Send(late, "Ned", "/SyncPlay/SetIgnoreWait", new { IgnoreWait = true });
        await Send(late, "Ned", "/SyncPlay/Leave");

        recorder.Note("-- unpause, then pause, while the paused group waits");
        await Buffering(guest, "Vera", 0, playing, playing: false);
        await Send(admin, "admin", "/SyncPlay/Unpause");
        await Send(guest, "Vera", "/SyncPlay/Pause");
        await Ready(guest, "Vera", 0, playing);

        recorder.Note("-- queue changes the waiting group cannot make: an item past the end, an unknown item, no previous item");
        await Buffering(guest, "Vera", 0, playing, playing: false);
        await Send(admin, "admin", "/SyncPlay/SetNewQueue", new { PlayingQueue = movies[..2], PlayingItemPosition = 5, StartPositionTicks = 0 });
        await Buffering(guest, "Vera", 0, playing, playing: false);
        await Send(admin, "admin", "/SyncPlay/SetPlaylistItem", new { PlaylistItemId = Guid.Parse("0badc0de-0000-4000-8000-000000000001") });
        await Buffering(guest, "Vera", 0, playing, playing: false);
        await Send(admin, "admin", "/SyncPlay/PreviousItem", new { PlaylistItemId = adminLog.Playlist[2] });
        await Send(admin, "admin", "/SyncPlay/PreviousItem", new { PlaylistItemId = playing });
        await Send(admin, "admin", "/SyncPlay/SetPlaylistItem", new { PlaylistItemId = adminLog.Playlist[2] });
        playing = adminLog.Playing;
        await Ready(admin, "admin", 0, playing);
        await Ready(guest, "Vera", 0, playing);
        await Buffering(guest, "Vera", 0, playing, playing: false);
        await Send(admin, "admin", "/SyncPlay/NextItem", new { PlaylistItemId = playing });

        recorder.Note("-- the group plays from a minute in");
        await Send(admin, "admin", "/SyncPlay/SetNewQueue", new { PlayingQueue = movies[..3], PlayingItemPosition = 0, StartPositionTicks = 60 * Second });
        playing = adminLog.Playing;
        await Ready(admin, "admin", 60 * Second, playing);
        await Ready(guest, "Vera", 60 * Second, playing);

        recorder.Note("-- a member buffers and recovers half a minute behind: the others resume when it catches up");
        await Buffering(guest, "Vera", 60 * Second, playing, playing: true);
        await Ready(admin, "admin", 60 * Second, playing);
        await Ready(guest, "Vera", 30 * Second, playing, playing: true);

        recorder.Note("-- a member buffers and reports a clock an hour off: it resumed late, everyone resumes");
        await Buffering(guest, "Vera", 60 * Second, playing, playing: true);
        await Ready(guest, "Vera", 60 * Second, playing, playing: true, when: DateTime.UtcNow.AddHours(-1));

        recorder.Note("-- a member buffers and reports a position far ahead: it is sent back");
        await Buffering(guest, "Vera", 60 * Second, playing, playing: true);
        await Ready(guest, "Vera", 200 * Second, playing, playing: true);
        await Ready(guest, "Vera", 60 * Second, playing, playing: true);

        recorder.Note("-- a member joins the playing group and is no longer waited for");
        await Send(late, "Ned", "/SyncPlay/Join", new { GroupId = group });
        await Send(late, "Ned", "/SyncPlay/SetIgnoreWait", new { IgnoreWait = true });
        await Send(late, "Ned", "/SyncPlay/Leave");

        recorder.Note("-- everyone leaves");
        await Send(guest, "Vera", "/SyncPlay/Leave");
        await Send(admin, "admin", "/SyncPlay/Leave");
        recorder.SwitchTo(admin, "admin");
        await recorder.SendAsync(HttpMethod.Get, "/SyncPlay/List");

        recorder.Verify(Suite, "flow-recovering-group");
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
