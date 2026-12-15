using System;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Session;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Which sessions each caller is shown, among sessions that can be remote controlled: those of
/// the administrator, of Ann (a plain user, on two devices), of Ben (who may control other users),
/// of Dee (allowed one device only), a session without a user, a session whose device id is blank,
/// and a session that has been quiet for an hour. Asked for by the administrator, Ann, Ben, Dee and
/// an API key, with and without a user to control, by device, and by how recently they were
/// active; then with Ann no longer sharing devices. Also: the hardware acceleration of a transcode,
/// as the administrator and Ann see it. Recorded: the sessions each request lists.
/// </summary>
/// <remarks>
/// A class of its own. The session without a user, the blank device, the quiet session, the
/// controllers that make sessions remote-controllable and the transcode are made in process.
/// </remarks>
public sealed class SessionVisibilityAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "SessionVisibility";

    private const string Client = "Visibility Client";

    private readonly AcceptanceApplicationFactory _factory;

    public SessionVisibilityAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task SessionVisibility_MatchRecording()
    {
        using var admin = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, admin);
        var token = TestContext.Current.CancellationToken;
        var sessions = _factory.Services.GetRequiredService<ISessionManager>();
        var adminId = JsonNode.Parse(await admin.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();

        var (annHttp, ann) = await SignInAsync(admin, "Ann", "vis-ann");
        using var annClient = annHttp;
        var (annTvHttp, _) = await SignInAsync(admin, "Ann", "vis-ann-tv", create: false);
        using var annTv = annTvHttp;
        var (benHttp, ben) = await SignInAsync(admin, "Ben", "vis-ben");
        using var benClient = benHttp;
        var (deeHttp, dee) = await SignInAsync(admin, "Dee", "vis-dee");
        using var deeClient = deeHttp;
        await SetPolicyAsync(admin, ben, p => p["EnableRemoteControlOfOtherUsers"] = true);
        await SetPolicyAsync(admin, dee, p =>
        {
            p["EnableAllDevices"] = false;
            p["EnabledDevices"] = new JsonArray("vis-dee");
        });

        await sessions.LogSessionActivity(Client, "1.0", "vis-shared", "Shared screen", "127.0.0.1", null);
        await sessions.LogSessionActivity(Client, "1.0", " ", "Blank device", "127.0.0.1", null);
        var quiet = await sessions.LogSessionActivity(Client, "1.0", "vis-quiet", "Quiet screen", "127.0.0.1", null);
        foreach (var session in sessions.Sessions.Where(s => s.Client == Client || s.DeviceId == "69420").ToList())
        {
            sessions.ReportCapabilities(null, session.Id, new ClientCapabilities { PlayableMediaTypes = [MediaType.Video], SupportsMediaControl = true });
            session.AddController(new RemoteController());
        }

        quiet.LastActivityDate = DateTime.UtcNow.AddHours(-1);

        using (await admin.PostAsync(new Uri("/Auth/Keys?app=Visibility", UriKind.Relative), null, token))
        {
        }

        var key = JsonNode.Parse(await admin.GetStringAsync("/Auth/Keys", token))!["Items"]!.AsArray().First(k => k!["AppName"]!.GetValue<string>() == "Visibility")!["AccessToken"]!.GetValue<string>();
        using var keyed = _factory.CreateClient();
        keyed.DefaultRequestHeaders.Add(AuthHelper.AuthHeaderName, $"MediaBrowser Token=\"{key}\"");

        async Task ListAsync(string who, HttpClient client, string query)
        {
            using var response = await client.GetAsync(new Uri("/Sessions" + query, UriKind.Relative), token);
            if (!response.IsSuccessStatusCode)
            {
                recorder.Note($"{who} {query}: {(int)response.StatusCode}");
                return;
            }

            var listed = JsonNode.Parse(await response.Content.ReadAsStringAsync(token))!.AsArray()
                .OfType<JsonObject>()
                .Where(s => s["Client"]?.GetValue<string>() is Client || s["DeviceId"]?.GetValue<string>() == "69420")
                .Select(s => $"{Shown(s["DeviceId"]?.GetValue<string>())}/{(s["UserId"]?.GetValue<string>() == adminId ? "administrator" : s["UserName"]?.GetValue<string>() ?? "-")}")
                .Order(StringComparer.Ordinal);
            recorder.Note($"{who} {(query.Length == 0 ? "(all)" : query)}: [{string.Join(", ", listed)}]");
        }

        recorder.Note("-- sessions listed");
        foreach (var query in new[] { string.Empty, "?deviceId=VIS-ANN", "?activeWithinSeconds=600", "?activeWithinSeconds=0", "?activeWithinSeconds=-5" })
        {
            await ListAsync("administrator", admin, query);
        }

        await ListAsync("Ann", annClient, string.Empty);
        await ListAsync("API key", keyed, string.Empty);

        recorder.Note("-- sessions that can be controlled");
        await ListAsync("administrator", admin, $"?controllableByUserId={ann}");
        await ListAsync("Ann", annClient, $"?controllableByUserId={ann}");
        await ListAsync("Ben", benClient, $"?controllableByUserId={ben}");
        await ListAsync("Dee", deeClient, $"?controllableByUserId={dee}");
        await ListAsync("API key", keyed, $"?controllableByUserId={ann}");

        await SetPolicyAsync(admin, ann, p => p["EnableSharedDeviceControl"] = false);
        recorder.Note("-- Ann no longer shares devices");
        await ListAsync("administrator", admin, $"?controllableByUserId={ann}");
        await ListAsync("Ann", annClient, $"?controllableByUserId={ann}");

        recorder.Note($"-- a user that does not exist: {sessions.GetSessions(Guid.NewGuid(), null, null, null, false).Count} sessions");

        recorder.Note("-- a transcode's hardware acceleration");
        sessions.ReportTranscodingInfo("vis-ann", new TranscodingInfo { HardwareAccelerationType = HardwareAccelerationType.vaapi, VideoCodec = "h264" });
        async Task AccelerationAsync(string who, HttpClient client)
        {
            var session = JsonNode.Parse(await client.GetStringAsync("/Sessions?deviceId=vis-ann", token))!.AsArray().FirstOrDefault();
            recorder.Note($"{who} sees: {session?["TranscodingInfo"]?["HardwareAccelerationType"]?.GetValue<string>() ?? "no transcode"}");
        }

        await AccelerationAsync("administrator", admin);
        await AccelerationAsync("Ann", annClient);
        await AccelerationAsync("administrator, afterwards", admin);

        recorder.Verify(Suite, "flow-session-visibility");
    }

    private static string Shown(string? deviceId) => string.IsNullOrWhiteSpace(deviceId) ? "(blank)" : deviceId;

    private static async Task SetPolicyAsync(HttpClient admin, string userId, Action<JsonObject> change)
    {
        var token = TestContext.Current.CancellationToken;
        var policy = JsonNode.Parse(await admin.GetStringAsync($"/Users/{userId}", token))!["Policy"]!.AsObject();
        change(policy);
        using var response = await admin.PostAsync(new Uri($"/Users/{userId}/Policy", UriKind.Relative), new StringContent(policy.ToJsonString(), Encoding.UTF8, "application/json"), token);
        response.EnsureSuccessStatusCode();
    }

    private async Task<(HttpClient Client, string UserId)> SignInAsync(HttpClient admin, string name, string deviceId, bool create = true)
    {
        var token = TestContext.Current.CancellationToken;
        string userId;
        if (create)
        {
            using var created = await admin.PostAsync(new Uri("/Users/New", UriKind.Relative), new StringContent(JsonSerializer.Serialize(new { Name = name, Password = name + "-secret" }), Encoding.UTF8, "application/json"), token);
            userId = JsonNode.Parse(await created.Content.ReadAsStringAsync(token))!["Id"]!.GetValue<string>();
        }
        else
        {
            userId = string.Empty;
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
        return (client, userId);
    }

    /// <summary>
    /// A controller that takes media control and drops what it is sent, as a connected remote
    /// control client would make a session controllable.
    /// </summary>
    private sealed class RemoteController : ISessionController
    {
        public bool IsSessionActive => true;

        public bool SupportsMediaControl => true;

        public Task SendMessage<T>(SessionMessageType name, Guid messageId, T data, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
