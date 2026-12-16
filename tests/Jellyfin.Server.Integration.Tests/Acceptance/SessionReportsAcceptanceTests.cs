using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// What a session makes of playback reports that name a version of a movie, that move to another
/// item without a start report, that carry no item, that pause twice, and that stop an item other
/// than the one playing; and which device name the session shows when the client sends another
/// name, after the administrator gives the device a name of its own, and after that.
/// </summary>
/// <remarks>
/// The files are not real media; the stand-in for ffprobe of <see cref="ProbedMediaAcceptanceTests"/>
/// gives each a run time of ten minutes. Every report says it is paused, so that the session's automatic
/// progress stays quiet. Recorded: the session's item and pause, the position kept for the movie
/// and for its version, and the playback entries of the activity log.
/// </remarks>
public sealed class SessionReportsAcceptanceTests : IClassFixture<SessionReportsAcceptanceTests.SessionReportsFactory>
{
    private const string Suite = "SessionReports";

    private const string Client = "Session Reports";

    private const string DeviceId = "reports-robin";

    private const string Probe = """
        { "streams": [ { "index": 0, "codec_name": "h264", "codec_type": "video", "width": 1280, "height": 720 } ], "format": { "format_name": "matroska", "duration": "600.0", "bit_rate": "1000000" } }
        """;

    private readonly SessionReportsFactory _factory;

    public SessionReportsAcceptanceTests(SessionReportsFactory factory)
    {
        _factory = factory;
    }

    private static StringContent Body(object value) => new(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json");

    private static string Header(string device) => $"MediaBrowser Client=\"{Client}\", DeviceId=\"{DeviceId}\", Device=\"{Uri.EscapeDataString(device)}\", Version=\"10.8.0\"";

    [Fact]
    public async Task SessionReports_MatchRecording()
    {
        using var admin = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, admin);
        var token = TestContext.Current.CancellationToken;
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "sessionreports-" + Path.GetFileName(_factory.Root));
        ProbedMediaAcceptanceTests.UseStandInProbe(_factory, root);
        foreach (var file in new[] { "Film (2000)/Film (2000) - 1080p.mkv", "Film (2000)/Film (2000) - 720p.mkv", "Other (2001)/Other (2001).mkv" })
        {
            OfflineLibraries.Write(root, file, [0x1A, 0x45, 0xDF, 0xA3]);
            OfflineLibraries.Write(root, file + ".probe.json", Probe);
        }

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, admin, "Report Movies", "movies", root);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        using (var created = await admin.PostAsync(new Uri("/Users/New", UriKind.Relative), Body(new { Name = "Robin", Password = "robin-secret" }), token))
        {
            recorder.Note($"Robin created: {(int)created.StatusCode}");
        }

        string accessToken;
        using (var anonymous = _factory.CreateClient())
        {
            anonymous.DefaultRequestHeaders.Add(AuthHelper.AuthHeaderName, Header("Robin's phone"));
            using var signedIn = await anonymous.PostAsync(new Uri("/Users/AuthenticateByName", UriKind.Relative), Body(new { Username = "Robin", Pw = "robin-secret" }), token);
            recorder.Note($"Robin signed in: {(int)signedIn.StatusCode}");
            accessToken = JsonNode.Parse(await signedIn.Content.ReadAsStringAsync(token))!["AccessToken"]!.GetValue<string>();
        }

        using var robin = Signed("Robin's phone");
        var user = JsonNode.Parse(await robin.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var movies = JsonNode.Parse(await robin.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie&enableImages=false", token))!["Items"]!.AsArray();
        var film = movies.First(m => m!["Name"]!.GetValue<string>().StartsWith("Film", StringComparison.Ordinal))!["Id"]!.GetValue<string>();
        var other = movies.First(m => m!["Name"]!.GetValue<string>().StartsWith("Other", StringComparison.Ordinal))!["Id"]!.GetValue<string>();
        var version = JsonNode.Parse(await robin.GetStringAsync($"/Items/{film}?userId={user}", token))!["MediaSources"]!.AsArray()
            .First(s => s!["Path"]!.GetValue<string>().EndsWith("720p.mkv", StringComparison.Ordinal))!["Id"]!.GetValue<string>();
        string? firstPause = null;

        await ReportAsync("start the movie, naming its 720p version", "/Sessions/Playing", new { ItemId = film, MediaSourceId = version, PositionTicks = 0L, IsPaused = true, PlayMethod = "DirectPlay" });
        await ReportAsync("progress at 5 minutes in the 720p version", "/Sessions/Playing/Progress", new { ItemId = film, MediaSourceId = version, PositionTicks = TimeSpan.FromMinutes(5).Ticks, IsPaused = true, PlayMethod = "DirectPlay" });
        await ReportAsync("progress at 5 minutes again, still paused", "/Sessions/Playing/Progress", new { ItemId = film, MediaSourceId = version, PositionTicks = TimeSpan.FromMinutes(5).Ticks, IsPaused = true, PlayMethod = "DirectPlay" });
        await ReportAsync("progress on the other movie without a start report", "/Sessions/Playing/Progress", new { ItemId = other, PositionTicks = TimeSpan.FromMinutes(1).Ticks, IsPaused = true, PlayMethod = "DirectPlay" });
        await ReportAsync("progress without an item", "/Sessions/Playing/Progress", new { PositionTicks = TimeSpan.FromMinutes(2).Ticks, IsPaused = true, PlayMethod = "DirectPlay" });
        await ReportAsync("stop the movie at 6 minutes in the 720p version, while the other movie plays", "/Sessions/Playing/Stopped", new { ItemId = film, MediaSourceId = version, PositionTicks = TimeSpan.FromMinutes(6).Ticks });

        recorder.Note("-- device names");
        await DeviceAsync("as signed in", robin);
        using (var renamed = Signed("Robin's tablet"))
        {
            await DeviceAsync("the client sends another name", renamed);
        }

        using (await admin.PostAsync(new Uri($"/Devices/Options?id={DeviceId}", UriKind.Relative), Body(new { CustomName = "Living room" }), token))
        {
        }

        await DeviceAsync("the administrator names the device", robin);
        using (var laptop = Signed("Robin's laptop"))
        {
            await DeviceAsync("the client sends a third name", laptop);
        }

        recorder.Note("-- playback in the activity log");
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
        var entries = JsonNode.Parse(await admin.GetStringAsync($"/System/ActivityLog/Entries?hasUserId=true&limit=500", token))!["Items"]!.AsArray()
            .OfType<JsonObject>()
            .Where(e => e["UserId"]?.GetValue<string>() == user && e["Type"]!.GetValue<string>().StartsWith("VideoPlayback", StringComparison.Ordinal))
            .OrderBy(e => e["Id"]!.GetValue<long>());
        foreach (var entry in entries)
        {
            recorder.Note($"{entry["Type"]}: {entry["Name"]}");
        }

        recorder.Verify(Suite, "session-reports");

        HttpClient Signed(string device)
        {
            var client = _factory.CreateClient();
            client.DefaultRequestHeaders.Add(AuthHelper.AuthHeaderName, Header(device) + $", Token={accessToken}");
            return client;
        }

        async Task<JsonObject> SessionAsync(HttpClient client)
            => (JsonObject)JsonNode.Parse(await client.GetStringAsync($"/Sessions?deviceId={DeviceId}", token))!.AsArray().Single()!;

        async Task ReportAsync(string title, string route, object body)
        {
            using var response = await robin.PostAsync(new Uri(route, UriKind.Relative), Body(body), token);
            var session = await SessionAsync(robin);
            var paused = session["LastPausedDate"]?.GetValue<string>();
            firstPause ??= paused;
            var data = JsonNode.Parse(await robin.GetStringAsync($"/UserItems/{film}/UserData?userId={user}", token))!;
            var versionData = JsonNode.Parse(await robin.GetStringAsync($"/UserItems/{version}/UserData?userId={user}", token))!;
            var otherData = JsonNode.Parse(await robin.GetStringAsync($"/UserItems/{other}/UserData?userId={user}", token))!;
            recorder.Note($"{title}: {(int)response.StatusCode}");
            recorder.Note($"  playing {session["NowPlayingItem"]?["Name"]?.ToString() ?? "nothing"}, paused since {(paused is null ? "-" : paused == firstPause ? "the first pause" : "a later pause")}");
            recorder.Note($"  positions: movie {data["PlaybackPositionTicks"]}, 720p version {versionData["PlaybackPositionTicks"]}, other movie {otherData["PlaybackPositionTicks"]}; played: {data["Played"]}, {versionData["Played"]}, {otherData["Played"]}");
        }

        async Task DeviceAsync(string title, HttpClient client)
        {
            var session = await SessionAsync(client);
            recorder.Note($"{title}: {session["DeviceName"]}");
        }
    }

#pragma warning disable CA1034 // Nested types should not be visible: the fixture belongs to this suite alone.
    /// <summary>
    /// The acceptance server of this suite alone, as its sessions keep what was played.
    /// </summary>
    public sealed class SessionReportsFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034
}
