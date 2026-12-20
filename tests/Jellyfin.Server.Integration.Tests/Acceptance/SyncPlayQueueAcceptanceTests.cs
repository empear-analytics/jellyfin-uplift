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
/// Acceptance tests for a SyncPlay group's play queue: a group made by a member already playing
/// a queue, shuffling with and without a playing item, queueing while shuffled, removing items
/// before the playing one and the playing one itself, clearing all but the playing item, and
/// next and previous under each repeat mode at the ends of the queue.
/// </summary>
/// <remarks>
/// A class of its own, apart from <see cref="SyncPlayAcceptanceTests"/>, so its users and
/// sessions do not show in other recordings. A shuffled playlist is listed sorted by item id;
/// the playing item stays first when the playlist is shuffled. Set JELLYFIN_ACCEPTANCE_RECORD=1
/// to (re)record.
/// </remarks>
[TestCaseOrderer(typeof(OrdinalTestCaseOrderer))]
public sealed class SyncPlayQueueAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "SyncPlay";
    private const string Client = "Jellyfin.Server%20Integration%20Tests";

    private readonly AcceptanceApplicationFactory _factory;

    public SyncPlayQueueAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task PlayQueue_MatchesRecording()
    {
        var library = await AcceptanceLibrary.GetAsync(_factory);
        using var admin = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, admin);
        var adminLog = Attach("69420", "admin");
        var (guest, _) = await SignInAsync(recorder, admin, "Quinn", "syncplay-quinn");
        var guestLog = Attach("syncplay-quinn", "Quinn");
        var movies = library.Movies.Select(m => m.Id).ToArray();

        async Task Send(HttpClient client, string who, string url, object? body = null)
        {
            recorder.SwitchTo(client, who);
            await recorder.SendAsync(HttpMethod.Post, url, body is null ? null : Json(body));
            recorder.NoteMessages(adminLog);
            recorder.NoteMessages(guestLog);
        }

        async Task ReadyAll()
        {
            var item = adminLog.Playing;
            await Send(admin, "admin", "/SyncPlay/Ready", new { When = DateTime.UtcNow, PositionTicks = 0, IsPlaying = false, PlaylistItemId = item });
            await Send(guest, "Quinn", "/SyncPlay/Ready", new { When = DateTime.UtcNow, PositionTicks = 0, IsPlaying = false, PlaylistItemId = item });
        }

        // The server keeps a session's queue only when playback stops (a finding: a group made by
        // a member that has only started playing a queue starts empty), so the queue is reported
        // with a stop, and playback of its second item started again.
        recorder.Note("-- a group made by a member that is playing the second of a queue of three, paused");
        var queue = movies[..3].Select((m, i) => new { Id = m, PlaylistItemId = "queue-" + i }).ToArray();
        await Send(admin, "admin", "/Sessions/Playing", new { ItemId = movies[1], PositionTicks = 0, IsPaused = true, NowPlayingQueue = queue });
        await Send(admin, "admin", "/Sessions/Playing/Stopped", new { ItemId = movies[1], PositionTicks = 0, NowPlayingQueue = queue });
        await Send(admin, "admin", "/Sessions/Playing", new { ItemId = movies[1], PositionTicks = 0, IsPaused = true, NowPlayingQueue = queue });
        recorder.SwitchTo(admin, "admin");
        var group = Property(await recorder.SendAsync(HttpMethod.Post, "/SyncPlay/New", Json(new { GroupName = "Queue room" })), "GroupId");
        recorder.NoteMessages(adminLog);
        await Send(guest, "Quinn", "/SyncPlay/Join", new { GroupId = group });
        await ReadyAll();

        recorder.Note("-- shuffled with the second playing; one queued last and one queued next while shuffled; sorted again");
        await Send(admin, "admin", "/SyncPlay/SetShuffleMode", new { Mode = "Shuffle" });
        await Send(admin, "admin", "/SyncPlay/Queue", new { ItemIds = new[] { movies[3] }, Mode = "Queue" });
        await Send(admin, "admin", "/SyncPlay/Queue", new { ItemIds = new[] { movies[4] }, Mode = "QueueNext" });
        await Send(admin, "admin", "/SyncPlay/SetShuffleMode", new { Mode = "Sorted" });

        recorder.Note("-- the item before the playing one removed, then the playing one, then the first and playing one");
        await Send(admin, "admin", "/SyncPlay/RemoveFromPlaylist", new { PlaylistItemIds = new[] { adminLog.Playlist[0] }, ClearPlaylist = false, ClearPlayingItem = false });
        await Send(admin, "admin", "/SyncPlay/RemoveFromPlaylist", new { PlaylistItemIds = new[] { adminLog.Playing }, ClearPlaylist = false, ClearPlayingItem = false });
        await ReadyAll();
        await Send(admin, "admin", "/SyncPlay/RemoveFromPlaylist", new { PlaylistItemIds = new[] { adminLog.Playlist[0], adminLog.Playing }.Distinct().ToArray(), ClearPlaylist = false, ClearPlayingItem = false });
        await ReadyAll();

        recorder.Note("-- a queue of three again: next and previous under each repeat mode at the ends");
        await Send(admin, "admin", "/SyncPlay/SetNewQueue", new { PlayingQueue = movies[..3], PlayingItemPosition = 0, StartPositionTicks = 0 });
        await ReadyAll();
        await Send(admin, "admin", "/SyncPlay/SetRepeatMode", new { Mode = "RepeatOne" });
        await Send(admin, "admin", "/SyncPlay/NextItem", new { PlaylistItemId = adminLog.Playing });
        await ReadyAll();
        await Send(admin, "admin", "/SyncPlay/PreviousItem", new { PlaylistItemId = adminLog.Playing });
        await ReadyAll();
        await Send(admin, "admin", "/SyncPlay/SetRepeatMode", new { Mode = "RepeatAll" });
        await Send(admin, "admin", "/SyncPlay/PreviousItem", new { PlaylistItemId = adminLog.Playing });
        await ReadyAll();
        await Send(admin, "admin", "/SyncPlay/NextItem", new { PlaylistItemId = adminLog.Playing });
        await ReadyAll();
        await Send(admin, "admin", "/SyncPlay/SetRepeatMode", new { Mode = "RepeatNone" });
        await Send(admin, "admin", "/SyncPlay/PreviousItem", new { PlaylistItemId = adminLog.Playing });
        await ReadyAll();
        await Send(admin, "admin", "/SyncPlay/SetPlaylistItem", new { PlaylistItemId = adminLog.Playlist[2] });
        await ReadyAll();
        await Send(admin, "admin", "/SyncPlay/NextItem", new { PlaylistItemId = adminLog.Playing });

        recorder.Note("-- shuffled, then all but the playing item cleared");
        await Send(admin, "admin", "/SyncPlay/SetNewQueue", new { PlayingQueue = movies[..3], PlayingItemPosition = 1, StartPositionTicks = 0 });
        await ReadyAll();
        await Send(admin, "admin", "/SyncPlay/SetShuffleMode", new { Mode = "Shuffle" });
        await Send(admin, "admin", "/SyncPlay/RemoveFromPlaylist", new { PlaylistItemIds = Array.Empty<Guid>(), ClearPlaylist = true, ClearPlayingItem = false });

        recorder.Note("-- everything cleared, shuffled with nothing playing, a new queue of one while shuffled, one queued");
        await Send(admin, "admin", "/SyncPlay/RemoveFromPlaylist", new { PlaylistItemIds = Array.Empty<Guid>(), ClearPlaylist = true, ClearPlayingItem = true });
        await Send(admin, "admin", "/SyncPlay/SetShuffleMode", new { Mode = "Sorted" });
        await Send(admin, "admin", "/SyncPlay/SetShuffleMode", new { Mode = "Shuffle" });
        await Send(admin, "admin", "/SyncPlay/SetNewQueue", new { PlayingQueue = movies[..1], PlayingItemPosition = 0, StartPositionTicks = 0 });
        await ReadyAll();
        await Send(admin, "admin", "/SyncPlay/Queue", new { ItemIds = new[] { movies[2] }, Mode = "Queue" });

        recorder.Note("-- everyone leaves");
        await Send(guest, "Quinn", "/SyncPlay/Leave");
        await Send(admin, "admin", "/SyncPlay/Leave");
        await Send(admin, "admin", "/Sessions/Playing/Stopped", new { ItemId = movies[1], PositionTicks = 0 });

        recorder.Verify(Suite, "flow-play-queue");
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
