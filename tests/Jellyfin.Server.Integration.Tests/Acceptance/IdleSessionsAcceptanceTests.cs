using System;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Emby.Server.Implementations.Session;
using Jellyfin.Server.Integration.Tests;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Session;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// What the server does with playback that a client stops reporting: a session that has not
/// checked in for more than five minutes is stopped where it last reported, and a session
/// paused for longer than the inactive-session threshold is sent a stop command. When nothing
/// plays any more the checks end. Recorded: the sessions' now-playing state, the saved
/// position, and the commands the session received.
/// </summary>
/// <remarks>
/// A class of its own. The checks run on timers every five minutes and every minute; the
/// suite sets the session's last check-in or pause back in time and makes the server's own
/// timer fire at once, rather than wait. The session has a <see cref="SessionMessageLog"/> in
/// place of its web socket.
/// </remarks>
public sealed class IdleSessionsAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "IdleSessions";
    private const string DeviceId = "idle-sessions-device";

    private readonly AcceptanceApplicationFactory _factory;

    public IdleSessionsAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task IdleSessions_MatchRecording()
    {
        var library = await AcceptanceLibrary.GetAsync(_factory);
        using var admin = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, admin);
        var token = TestContext.Current.CancellationToken;
        var sessions = (SessionManager)_factory.Services.GetRequiredService<ISessionManager>();

        var configuration = JsonNode.Parse(await admin.GetStringAsync("/System/Configuration", token))!.AsObject();
        configuration["InactiveSessionThreshold"] = 1;
        using (var content = new StringContent(configuration.ToJsonString(), Encoding.UTF8, "application/json"))
        using (var response = await admin.PostAsync(new Uri("/System/Configuration", UriKind.Relative), content, token))
        {
            recorder.Note($"inactive after 1 minute: {(int)response.StatusCode}");
        }

        var (client, userId) = await SignInAsync(admin, "Idler");
        using var idler = client;
        recorder.SwitchTo(idler, "Idler");
        await recorder.SendAsync(HttpMethod.Post, "/Sessions/Capabilities?playableMediaTypes=Video&supportsMediaControl=true");
        var session = sessions.Sessions.First(s => s.DeviceId == DeviceId);
        var log = new SessionMessageLog("Idler", SessionMessageType.Playstate);
        session.AddController(log);

        var first = library.Movies[0].Id;
        var second = library.Movies[1].Id;

        recorder.Note("-- a session that stops checking in while playing");
        await recorder.SendAsync(HttpMethod.Post, "/Sessions/Playing", JsonSerializer.Serialize(new { ItemId = first, PositionTicks = 600_000_000L, CanSeek = true }));
        await recorder.SendAsync(HttpMethod.Post, "/Sessions/Playing/Progress", JsonSerializer.Serialize(new { ItemId = first, PositionTicks = 6_000_000_000L, IsPaused = false }));
        session.LastPlaybackCheckIn = DateTime.UtcNow.AddMinutes(-10);
        Fire(sessions, "_idleTimer");
        await UntilAsync(() => session.NowPlayingItem is null);
        NoteSession(recorder, session);
        await NotePositionAsync(recorder, idler, userId, first);

        recorder.Note("-- a session left paused");
        await recorder.SendAsync(HttpMethod.Post, "/Sessions/Playing", JsonSerializer.Serialize(new { ItemId = second, PositionTicks = 300_000_000L, CanSeek = true }));
        await recorder.SendAsync(HttpMethod.Post, "/Sessions/Playing/Progress", JsonSerializer.Serialize(new { ItemId = second, PositionTicks = 450_000_000L, IsPaused = true }));
        session.LastPausedDate = DateTime.UtcNow.AddMinutes(-10);
        Fire(sessions, "_inactiveTimer");
        await UntilAsync(() => Pending(log) > 0);
        recorder.NoteMessages(log);

        // The idle check passes over a session that checked in lately.
        Fire(sessions, "_idleTimer");
        await Task.Delay(500, token);
        NoteSession(recorder, session);

        recorder.Note("-- the client stops; with nothing playing the checks end");
        await recorder.SendAsync(HttpMethod.Post, "/Sessions/Playing/Stopped", JsonSerializer.Serialize(new { ItemId = second, PositionTicks = 450_000_000L }));
        Fire(sessions, "_idleTimer");
        Fire(sessions, "_inactiveTimer");
        await UntilAsync(() => Timer(sessions, "_idleTimer") is null && Timer(sessions, "_inactiveTimer") is null);
        recorder.Note($"idle check running: {Timer(sessions, "_idleTimer") is not null}, inactive check running: {Timer(sessions, "_inactiveTimer") is not null}");

        recorder.Verify(Suite, "flow-idle-sessions");
    }

    // The log keeps its messages until they are drained; how many wait is read without draining.
    private static int Pending(SessionMessageLog log)
        => ((System.Collections.ICollection)typeof(SessionMessageLog).GetField("_pending", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(log)!).Count;

    private static Timer? Timer(SessionManager sessions, string field)
        => (Timer?)typeof(SessionManager).GetField(field, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(sessions);

    private static void Fire(SessionManager sessions, string field)
        => Timer(sessions, field)?.Change(TimeSpan.Zero, TimeSpan.FromMinutes(5));

    private static async Task UntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++)
        {
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }
    }

    private static void NoteSession(HttpRecorder recorder, SessionInfo session)
        => recorder.Note($"now playing: {session.NowPlayingItem?.Name ?? "nothing"}, paused: {session.PlayState.IsPaused}");

    private static async Task NotePositionAsync(HttpRecorder recorder, HttpClient client, string userId, Guid item)
    {
        var data = JsonNode.Parse(await client.GetStringAsync($"/UserItems/{item:N}/UserData?userId={userId}", TestContext.Current.CancellationToken))!;
        recorder.Note($"saved position: {data["PlaybackPositionTicks"]}, play count: {data["PlayCount"]}");
    }

    private async Task<(HttpClient Client, string UserId)> SignInAsync(HttpClient admin, string name)
    {
        var token = TestContext.Current.CancellationToken;
        using var created = await admin.PostAsync(new Uri("/Users/New", UriKind.Relative), new StringContent(JsonSerializer.Serialize(new { Name = name, Password = name + "-secret" }), Encoding.UTF8, "application/json"), token);
        var userId = JsonNode.Parse(await created.Content.ReadAsStringAsync(token))!["Id"]!.GetValue<string>();
        var header = $"MediaBrowser Client=\"Acceptance\", DeviceId=\"{DeviceId}\", Device=\"Idle%20device\", Version=\"10.8.0\"";
        using var anonymous = _factory.CreateClient();
        anonymous.DefaultRequestHeaders.Add(AuthHelper.AuthHeaderName, header);
        using var response = await anonymous.PostAsync(
            new Uri("/Users/AuthenticateByName", UriKind.Relative),
            new StringContent(JsonSerializer.Serialize(new { Username = name, Pw = name + "-secret" }), Encoding.UTF8, "application/json"),
            token);
        response.EnsureSuccessStatusCode();
        var accessToken = JsonNode.Parse(await response.Content.ReadAsStringAsync(token))!["AccessToken"]!.GetValue<string>();
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(AuthHelper.AuthHeaderName, header + $", Token={accessToken}");
        return (client, userId);
    }
}
