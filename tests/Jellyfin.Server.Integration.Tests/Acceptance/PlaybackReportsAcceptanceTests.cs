using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Emby.Server.Implementations.Library;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Session;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// What Kim's playback reports lead to beyond her own data: which live streams are closed as play
/// sessions on them change, stop, or are asked to close by session or by play session; what the
/// progress and stop events carry; and whether a transcode's details stay with the session after a
/// report that does not transcode. Recorded: the live streams closed after each step, the events
/// raised, and the session's transcode codec.
/// </summary>
/// <remarks>
/// Every progress report says it is paused, so that the session's automatic progress, which
/// would report again each second, stays quiet; automatic reports are left out of the events.
/// The suite's own server wraps the media source manager to note the live streams it is asked to
/// close; the streams themselves are names only. Closing by play session, the transcode details,
/// a report that transcodes (the API takes one without a transcoding job as direct play) and the
/// event handlers are done in process.
/// </remarks>
public sealed class PlaybackReportsAcceptanceTests : IClassFixture<PlaybackReportsAcceptanceTests.PlaybackReportsFactory>
{
    private const string Suite = "PlaybackReports";

    private const string Client = "Reports Client";

    private readonly PlaybackReportsFactory _factory;

    public PlaybackReportsAcceptanceTests(PlaybackReportsFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task PlaybackReports_MatchRecording()
    {
        var library = await AcceptanceLibrary.GetAsync(_factory);
        using var admin = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, admin);
        var token = TestContext.Current.CancellationToken;
        var sessions = _factory.Services.GetRequiredService<ISessionManager>();
        var closed = _factory.Services.GetRequiredService<CloseLog>();
        var movie = library.Movies[0];

        var kim = await SignInAsync(admin, "Kim", "reports-kim");
        using var kimHttp = kim;
        var session = sessions.Sessions.First(s => s.DeviceId == "reports-kim");

        var events = new ConcurrentQueue<string>();
        sessions.PlaybackProgress += (_, e) =>
        {
            if (!e.IsAutomated)
            {
                events.Enqueue(string.Create(CultureInfo.InvariantCulture, $"progress: item {e.Item?.Name ?? "-"}, users {string.Join("+", e.Users.Select(u => u.Username))}, position {e.PlaybackPositionTicks?.ToString(CultureInfo.InvariantCulture) ?? "-"}, media source {Same(e.MediaSourceId, e.Item?.Id)}, device {e.DeviceId}, client {e.ClientName}, paused {e.IsPaused}, play session {e.PlaySessionId ?? "-"}, automated {e.IsAutomated}"));
            }
        };
        sessions.PlaybackStopped += (_, e) => events.Enqueue(string.Create(CultureInfo.InvariantCulture, $"stopped: item {e.Item?.Name ?? "-"}, users {string.Join("+", e.Users.Select(u => u.Username))}, position {e.PlaybackPositionTicks?.ToString(CultureInfo.InvariantCulture) ?? "-"}, played to completion {e.PlayedToCompletion}, media source {Same(e.MediaSourceId, e.Item?.Id)}, media info {e.MediaInfo?.Name ?? "-"}, device {e.DeviceId}, client {e.ClientName}, play session {e.PlaySessionId ?? "-"}"));

        async Task SendAsync(string label, string path, object body, int expectedEvents = 0)
        {
            using var response = await kimHttp.PostAsync(new Uri(path, UriKind.Relative), new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"), token);
            recorder.Note($"{label}: {(int)response.StatusCode}");
            await NoteEventsAsync(expectedEvents);
            NoteClosed();
        }

        async Task CloseAsync(string label, string liveStreamId, string by)
        {
            await sessions.CloseLiveStreamIfNeededAsync(liveStreamId, by);
            recorder.Note($"{label}");
            NoteClosed();
        }

        async Task NoteEventsAsync(int expected)
        {
            for (var i = 0; i < 100 && events.Count < expected; i++)
            {
                await Task.Delay(50, token);
            }

            while (events.TryDequeue(out var e))
            {
                recorder.Note("  event " + e);
            }
        }

        void NoteClosed()
        {
            recorder.Note($"  closed: [{string.Join(", ", closed.Take())}]");
        }

        object Progress(string? stream, string? playSession, long position = 0) => new { ItemId = movie.Id, LiveStreamId = stream, PlaySessionId = playSession, PositionTicks = position, PlayMethod = "DirectStream", IsPaused = true };

        recorder.Note("-- one live stream, its play session changing");
        await SendAsync("progress on s1 in play session p1", "/Sessions/Playing/Progress", Progress("s1", "p1"), 1);
        await CloseAsync("close s1 for an unknown play session", "s1", "p-unknown");
        await SendAsync("progress on s1 in play session p2", "/Sessions/Playing/Progress", Progress("s1", "p2"), 1);
        await CloseAsync("close s1 for play session p1", "s1", "p1");
        await CloseAsync("close s1 for play session p2", "s1", "p2");
        await CloseAsync("close s1 for Kim's session", "s1", session.Id);

        recorder.Note("-- a live stream reported without a play session first");
        await SendAsync("progress on s2 without a play session", "/Sessions/Playing/Progress", Progress("s2", null), 1);
        await SendAsync("progress on s2 in play session p5", "/Sessions/Playing/Progress", Progress("s2", "p5"), 1);
        await CloseAsync("close s2 for play session p5", "s2", "p5");
        await SendAsync("progress on s3 without a play session", "/Sessions/Playing/Progress", Progress("s3", null), 1);
        await SendAsync("progress on s3 without a play session again", "/Sessions/Playing/Progress", Progress("s3", null), 1);
        await CloseAsync("close s3 for Kim's session", "s3", session.Id);

        recorder.Note("-- stops");
        await SendAsync("progress on s4 in play session p6", "/Sessions/Playing/Progress", Progress("s4", "p6"), 1);
        await SendAsync("stop on s4 at a negative position", "/Sessions/Playing/Stopped", new { ItemId = movie.Id, LiveStreamId = "s4", PlaySessionId = "p6", PositionTicks = -1L });
        await SendAsync("progress on s5 in play session p7", "/Sessions/Playing/Progress", Progress("s5", "p7", TimeSpan.FromMinutes(5).Ticks), 1);
        await SendAsync("stop on s5 near the end", "/Sessions/Playing/Stopped", new { ItemId = movie.Id, LiveStreamId = "s5", PlaySessionId = "p7", PositionTicks = TimeSpan.FromMinutes(88).Ticks }, 1);
        await CloseAsync("close s5 for play session p7", "s5", "p7");
        await SendAsync("stop without a position or media source, nothing playing", "/Sessions/Playing/Stopped", new { ItemId = library.Movies[1].Id }, 1);

        recorder.Note("-- a transcode's details");
        async Task NoteTranscodeAsync(string label)
        {
            var listed = JsonNode.Parse(await admin.GetStringAsync("/Sessions?deviceId=reports-kim", token))!.AsArray().FirstOrDefault();
            recorder.Note($"{label}: transcode codec {listed?["TranscodingInfo"]?["VideoCodec"]?.GetValue<string>() ?? "none"}");
        }

        await SendAsync("progress, playing directly, to start playing", "/Sessions/Playing/Progress", new { ItemId = movie.Id, PositionTicks = 0L, PlayMethod = "DirectPlay", IsPaused = true }, 1);
        sessions.ReportTranscodingInfo("reports-kim", new TranscodingInfo { VideoCodec = "h264", HardwareAccelerationType = HardwareAccelerationType.none });
        await NoteTranscodeAsync("reported");
        await sessions.OnPlaybackProgress(new PlaybackProgressInfo { SessionId = session.Id, ItemId = movie.Id, PositionTicks = 0, PlayMethod = PlayMethod.Transcode, IsPaused = true });
        await NoteEventsAsync(1);
        await NoteTranscodeAsync("after a report that transcodes, made in process");
        await SendAsync("progress over HTTP saying it transcodes, with no transcoding job", "/Sessions/Playing/Progress", new { ItemId = movie.Id, PositionTicks = 0L, PlayMethod = "Transcode", IsPaused = true }, 1);
        await NoteTranscodeAsync("after it");
        sessions.ReportTranscodingInfo("reports-kim", new TranscodingInfo { VideoCodec = "hevc", HardwareAccelerationType = HardwareAccelerationType.none });
        await SendAsync("progress, playing directly", "/Sessions/Playing/Progress", new { ItemId = movie.Id, PositionTicks = 0L, PlayMethod = "DirectPlay", IsPaused = true }, 1);
        await NoteTranscodeAsync("after a report that plays directly");

        recorder.Verify(Suite, "flow-playback-reports");
    }

    private static string Same(string? mediaSourceId, Guid? itemId)
        => mediaSourceId is null ? "-" : string.Equals(mediaSourceId, itemId?.ToString("N", CultureInfo.InvariantCulture), StringComparison.Ordinal) ? "the item's own" : "another";

    private async Task<HttpClient> SignInAsync(HttpClient admin, string name, string deviceId)
    {
        var token = TestContext.Current.CancellationToken;
        using (await admin.PostAsync(new Uri("/Users/New", UriKind.Relative), new StringContent(JsonSerializer.Serialize(new { Name = name, Password = name + "-secret" }), Encoding.UTF8, "application/json"), token))
        {
        }

        var header = $"MediaBrowser Client=\"{Client}\", DeviceId=\"{deviceId}\", Device=\"{name}%27s%20device\", Version=\"1.0\"";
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
        return client;
    }

#pragma warning disable CA1034 // Nested types should not be visible: the fixture and its proxy belong to this suite alone.
    /// <summary>
    /// The live streams the media source manager was asked to close, in order.
    /// </summary>
    public sealed class CloseLog
    {
        private readonly ConcurrentQueue<string> _closed = new();

        /// <summary>
        /// Notes a live stream asked to close.
        /// </summary>
        /// <param name="id">The live stream.</param>
        public void Add(string id) => _closed.Enqueue(id);

        /// <summary>
        /// Takes the live streams noted since the last call.
        /// </summary>
        /// <returns>The live streams.</returns>
        public IReadOnlyList<string> Take()
        {
            var taken = new List<string>();
            while (_closed.TryDequeue(out var id))
            {
                taken.Add(id);
            }

            return taken;
        }
    }

    /// <summary>
    /// Passes every call on to the media source manager, noting the live streams it closes.
    /// </summary>
    public class CloseRecordingProxy : DispatchProxy
    {
        internal IMediaSourceManager? Inner { get; set; }

        internal CloseLog? Log { get; set; }

        /// <inheritdoc />
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            ArgumentNullException.ThrowIfNull(targetMethod);
            if (targetMethod.Name == nameof(IMediaSourceManager.CloseLiveStream) && args is [string id])
            {
                Log!.Add(id);
            }

            try
            {
                return targetMethod.Invoke(Inner, args);
            }
            catch (TargetInvocationException e) when (e.InnerException is not null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw();
                throw;
            }
        }
    }

    /// <summary>
    /// The acceptance server of this suite alone, with its media source manager wrapped.
    /// </summary>
    public sealed class PlaybackReportsFactory : AcceptanceApplicationFactory
    {
        /// <inheritdoc />
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IMediaSourceManager>();
                services.AddSingleton<CloseLog>();
                services.AddSingleton<MediaSourceManager>();
                services.AddSingleton<IMediaSourceManager>(sp =>
                {
                    var proxy = DispatchProxy.Create<IMediaSourceManager, CloseRecordingProxy>();
                    var recording = (CloseRecordingProxy)(object)proxy;
                    recording.Inner = sp.GetRequiredService<MediaSourceManager>();
                    recording.Log = sp.GetRequiredService<CloseLog>();
                    return proxy;
                });
            });
        }
    }
#pragma warning restore CA1034
}
