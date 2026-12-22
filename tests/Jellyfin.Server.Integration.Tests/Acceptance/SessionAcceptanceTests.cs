using System;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Jellyfin.Server.Integration.Tests;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Session;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Acceptance tests for sessions: what an administrator's play, playstate and general commands
/// send to another user's session, for every kind of item; users added to a session; reports of
/// playback; who may see and control which sessions; and signing out.
/// </summary>
/// <remarks>
/// A class of its own, on the shared library. The other user's session has a
/// <see cref="SessionMessageLog"/> in place of its web socket, and the recording lists the
/// messages it receives after each request. Set JELLYFIN_ACCEPTANCE_RECORD=1 to (re)record.
/// </remarks>
[TestCaseOrderer(typeof(OrdinalTestCaseOrderer))]
public sealed class SessionAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "Sessions";
    private const string Client = "Jellyfin Acceptance";

    private readonly AcceptanceApplicationFactory _factory;

    public SessionAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task PlayCommands_MatchRecording()
    {
        var library = await AcceptanceLibrary.GetAsync(_factory);
        using var admin = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, admin);
        var (client, _) = await SignInAsync(recorder, admin, "Pat", "sessions-pat");
        using var pat = client;
        var log = Attach("sessions-pat", "Pat", SessionMessageType.Play, SessionMessageType.Playstate, SessionMessageType.GeneralCommand);
        recorder.SwitchTo(pat, "Pat");
        await recorder.SendAsync(HttpMethod.Post, "/Sessions/Capabilities?playableMediaTypes=Audio,Video&supportedCommands=DisplayMessage,SetVolume,SetAudioStreamIndex,ToggleMute&supportsMediaControl=true");
        recorder.SwitchTo(admin, "administrator");
        var session = await SessionIdAsync(admin, "sessions-pat");

        var playlist = Property(await recorder.SendAsync(HttpMethod.Post, "/Playlists", Json(new { Name = "Session List", Ids = new[] { library.Tracks[0].Id, library.Movies[0].Id }, MediaType = "Audio" })), "Id");
        var items = new (string Name, string Id)[]
        {
            ("a movie", library.Movies[0].Id.ToString("N")),
            ("two movies", $"{library.Movies[0].Id:N},{library.Movies[1].Id:N}"),
            ("the series", library.Series.Id.ToString("N")),
            ("an episode", library.Episodes[1].Id.ToString("N")),
            ("the album", library.Album.Id.ToString("N")),
            ("the artist", library.Artist.Id.ToString("N")),
            ("a track", library.Tracks[0].Id.ToString("N")),
            ("the movie library", library.Folders["movies"].Id.ToString("N")),
            ("the music library", library.Folders["music"].Id.ToString("N")),
            ("a playlist", playlist),
            ("an unknown item", "0badc0de000040008000000000000001")
        };
        foreach (var (name, id) in items)
        {
            recorder.Note($"-- play {name}");
            await recorder.SendAsync(HttpMethod.Post, $"/Sessions/{session}/Playing?playCommand=PlayNow&itemIds={id}");
            recorder.NoteMessages(log);
        }

        recorder.Note("-- the other play commands, and the options of a command");
        foreach (var command in new[] { "PlayNext", "PlayLast", "PlayInstantMix", "PlayShuffle" })
        {
            log.Unordered = command is "PlayInstantMix" or "PlayShuffle";
            await recorder.SendAsync(HttpMethod.Post, $"/Sessions/{session}/Playing?playCommand={command}&itemIds={library.Album.Id:N}");
            recorder.NoteMessages(log);
        }

        log.Unordered = false;
        await recorder.SendAsync(HttpMethod.Post, $"/Sessions/{session}/Playing?playCommand=PlayNow&itemIds={library.Movies[0].Id:N}&startPositionTicks=50000000&mediaSourceId={library.Movies[0].Id:N}&audioStreamIndex=1&subtitleStreamIndex=2&startIndex=0");
        recorder.NoteMessages(log);
        await recorder.SendAsync(HttpMethod.Post, $"/Sessions/{session}/Playing?playCommand=PlayNow&itemIds={library.Series.Id:N}&startIndex=1");
        recorder.NoteMessages(log);

        recorder.Note("-- playstate and general commands");
        foreach (var command in new[] { "Stop", "Pause", "Unpause", "NextTrack", "PreviousTrack", "Rewind", "FastForward", "PlayPause" })
        {
            await recorder.SendAsync(HttpMethod.Post, $"/Sessions/{session}/Playing/{command}");
            recorder.NoteMessages(log);
        }

        await recorder.SendAsync(HttpMethod.Post, $"/Sessions/{session}/Playing/Seek?seekPositionTicks=120000000");
        recorder.NoteMessages(log);
        await recorder.SendAsync(HttpMethod.Post, $"/Sessions/{session}/Message", Json(new { Header = "Hello", Text = "From the admin", TimeoutMs = 5000 }));
        recorder.NoteMessages(log);
        await recorder.SendAsync(HttpMethod.Post, $"/Sessions/{session}/Command", Json(new { Name = "SetVolume", Arguments = new { Volume = "40" } }));
        recorder.NoteMessages(log);
        await recorder.SendAsync(HttpMethod.Post, $"/Sessions/{session}/Command/ToggleMute");
        recorder.NoteMessages(log);
        await recorder.SendAsync(HttpMethod.Post, $"/Sessions/{session}/System/GoHome");
        recorder.NoteMessages(log);

        recorder.Verify(Suite, "flow-play-commands");
    }

    [Fact]
    public async Task UsersAndControl_MatchRecording()
    {
        var library = await AcceptanceLibrary.GetAsync(_factory);
        using var admin = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, admin);
        var (quinnClient, quinn) = await SignInAsync(recorder, admin, "Quinn", "sessions-quinn");
        using var quinnHttp = quinnClient;
        var (robinClient, robin) = await SignInAsync(recorder, admin, "Robin", "sessions-robin");
        using var robinHttp = robinClient;
        var quinnSession = await SessionIdAsync(admin, "sessions-quinn");
        var adminSession = await SessionIdAsync(admin, "69420");

        recorder.Note("-- users added to a session, and taken away");
        await recorder.SendAsync(HttpMethod.Post, $"/Sessions/{quinnSession}/User/{robin}");
        await recorder.SendAsync(HttpMethod.Post, $"/Sessions/{quinnSession}/User/{robin}");
        await recorder.SendAsync(HttpMethod.Get, "/Sessions?deviceId=sessions-quinn");
        await recorder.SendAsync(HttpMethod.Delete, $"/Sessions/{quinnSession}/User/{robin}");
        await recorder.SendAsync(HttpMethod.Delete, $"/Sessions/{quinnSession}/User/{robin}");
        await recorder.SendAsync(HttpMethod.Post, $"/Sessions/{quinnSession}/User/{quinn}");

        recorder.Note("-- who sees and controls which sessions");
        await recorder.SendAsync(HttpMethod.Get, $"/Sessions?controllableByUserId={quinn}");
        await recorder.SendAsync(HttpMethod.Get, $"/Sessions?controllableByUserId={robin}&activeWithinSeconds=600");
        recorder.SwitchTo(quinnHttp, "Quinn");
        await recorder.SendAsync(HttpMethod.Get, "/Sessions");
        await recorder.SendAsync(HttpMethod.Get, $"/Sessions?controllableByUserId={quinn}");
        await recorder.SendAsync(HttpMethod.Post, $"/Sessions/{adminSession}/Playing?playCommand=PlayNow&itemIds={library.Movies[0].Id:N}");
        await recorder.SendAsync(HttpMethod.Post, $"/Sessions/{adminSession}/Command/GoHome");
        await recorder.SendAsync(HttpMethod.Post, $"/Sessions/{adminSession}/User/{quinn}");
        recorder.SwitchTo(admin, "administrator");
        var policy = JsonNode.Parse(await admin.GetStringAsync($"/Users/{quinn}", TestContext.Current.CancellationToken))!["Policy"]!.AsObject();
        policy["EnableRemoteControlOfOtherUsers"] = true;
        policy["EnableSharedDeviceControl"] = true;
        await recorder.SendAsync(HttpMethod.Post, $"/Users/{quinn}/Policy", policy.ToJsonString());
        recorder.SwitchTo(quinnHttp, "Quinn");
        await recorder.SendAsync(HttpMethod.Get, $"/Sessions?controllableByUserId={quinn}");
        await recorder.SendAsync(HttpMethod.Post, $"/Sessions/{adminSession}/Command/GoHome");

        recorder.Note("-- Quinn reports playback, with the options a report can carry");
        await recorder.SendAsync(HttpMethod.Post, "/Sessions/Playing", Json(new { ItemId = library.Movies[2].Id, PlaySessionId = "quinn-play", PositionTicks = 0, CanSeek = true, PlayMethod = "DirectPlay", AudioStreamIndex = 1, PlaybackOrder = "Default", RepeatMode = "RepeatNone" }));
        await recorder.SendAsync(HttpMethod.Post, "/Sessions/Playing/Progress", Json(new { ItemId = library.Movies[2].Id, PlaySessionId = "quinn-play", PositionTicks = 100000000, IsPaused = true, IsMuted = true, VolumeLevel = 30, EventName = "Pause", RepeatMode = "RepeatAll", ShuffleMode = "Shuffle", PlaybackOrder = "Shuffle", PlaybackRate = 1.5 }));
        await recorder.SendAsync(HttpMethod.Post, "/Sessions/Playing/Progress", Json(new { ItemId = library.Movies[2].Id, PlaySessionId = "quinn-play", PositionTicks = 200000000, EventName = "TimeUpdate", NowPlayingQueue = new[] { new { Id = library.Movies[2].Id, PlaylistItemId = "p1" } } }));
        await recorder.SendAsync(HttpMethod.Post, "/Sessions/Playing/Ping?playSessionId=quinn-play");
        recorder.SwitchTo(admin, "administrator");
        await recorder.SendAsync(HttpMethod.Get, "/Sessions?deviceId=sessions-quinn");
        recorder.SwitchTo(quinnHttp, "Quinn");
        await recorder.SendAsync(HttpMethod.Post, "/Sessions/Playing/Stopped", Json(new { ItemId = library.Movies[2].Id, PlaySessionId = "quinn-play", PositionTicks = 300000000, Failed = true }));
        await recorder.SendAsync(HttpMethod.Post, "/Sessions/Playing/Stopped", Json(new { ItemId = library.Movies[3].Id, PositionTicks = 10 }));
        await recorder.SendAsync(HttpMethod.Post, "/Sessions/Playing/Progress", Json(new { ItemId = library.Movies[3].Id }));

        recorder.Note("-- capabilities in full, a device name, and signing out");
        await recorder.SendAsync(HttpMethod.Post, "/Sessions/Capabilities/Full", Json(new { PlayableMediaTypes = new[] { "Video" }, SupportedCommands = new[] { "DisplayMessage" }, SupportsMediaControl = true, SupportsPersistentIdentifier = false, AppStoreUrl = "https://example.org/app", IconUrl = "https://example.org/icon.png" }));
        recorder.SwitchTo(admin, "administrator");
        await recorder.SendAsync(HttpMethod.Post, "/Devices/Options?id=sessions-quinn", Json(new { CustomName = "Quinn's tablet" }));
        await recorder.SendAsync(HttpMethod.Get, "/Sessions?deviceId=sessions-quinn");
        recorder.SwitchTo(quinnHttp, "Quinn");
        await recorder.SendAsync(HttpMethod.Post, "/Sessions/Logout");
        await recorder.SendAsync(HttpMethod.Get, "/Sessions");
        recorder.SwitchTo(admin, "administrator");
        await recorder.SendAsync(HttpMethod.Get, "/Sessions?deviceId=sessions-quinn");
        await recorder.SendAsync(HttpMethod.Get, "/Sessions?deviceId=sessions-robin");

        recorder.Verify(Suite, "flow-users-and-control");
    }

    private static string Json(object value) => JsonSerializer.Serialize(value);

    private static string Property(string json, string name)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.GetProperty(name).ToString();
    }

    private static async Task<string> SessionIdAsync(HttpClient admin, string deviceId)
    {
        var sessions = JsonNode.Parse(await admin.GetStringAsync($"/Sessions?deviceId={deviceId}", TestContext.Current.CancellationToken))!.AsArray();
        return sessions[0]!["Id"]!.GetValue<string>();
    }

    private SessionMessageLog Attach(string deviceId, string name, params SessionMessageType[] types)
    {
        var session = _factory.Services.GetRequiredService<ISessionManager>().Sessions.First(s => s.DeviceId == deviceId);
        var log = new SessionMessageLog(name, types);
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
