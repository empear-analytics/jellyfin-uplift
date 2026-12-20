using System;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Jellyfin.Server.Integration.Tests;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// The rules sessions keep: a user allowed one session at a time, a user allowed only some
/// devices, a user not allowed to play media sent something to play, playback reported without
/// a position and on a live stream, a device's custom name set and cleared, and who sees which
/// sessions (an API key, an unknown user to control).
/// </summary>
public sealed class SessionRulesAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "SessionRules";
    private const string Client = "Jellyfin Acceptance";

    private readonly AcceptanceApplicationFactory _factory;

    public SessionRulesAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task SessionRules_MatchRecording()
    {
        var library = await AcceptanceLibrary.GetAsync(_factory);
        using var admin = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, admin);
        var token = TestContext.Current.CancellationToken;

        async Task<string> NewUserAsync(string name, Action<JsonObject> policy)
        {
            string id;
            using (var response = await admin.PostAsync(new Uri("/Users/New", UriKind.Relative), Body(new { Name = name, Password = name + "-secret" }), token))
            {
                id = JsonNode.Parse(await response.Content.ReadAsStringAsync(token))!["Id"]!.GetValue<string>();
            }

            var current = JsonNode.Parse(await admin.GetStringAsync($"/Users/{id}", token))!["Policy"]!.AsObject();
            policy(current);
            using (await admin.PostAsync(new Uri($"/Users/{id}/Policy", UriKind.Relative), new StringContent(current.ToJsonString(), Encoding.UTF8, "application/json"), token))
            {
            }

            return id;
        }

        async Task<HttpClient?> SignInAsync(string title, string name, string deviceId)
        {
            var header = $"MediaBrowser Client=\"{Client}\", DeviceId=\"{deviceId}\", Device=\"{name}%27s%20phone\", Version=\"10.8.0\"";
            using var anonymous = _factory.CreateClient();
            anonymous.DefaultRequestHeaders.Add(AuthHelper.AuthHeaderName, header);
            using var response = await anonymous.PostAsync(new Uri("/Users/AuthenticateByName", UriKind.Relative), Body(new { Username = name, Pw = name + "-secret" }), token);
            recorder.Note($"{title}: {(int)response.StatusCode}");
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var accessToken = JsonNode.Parse(await response.Content.ReadAsStringAsync(token))!["AccessToken"]!.GetValue<string>();
            var client = _factory.CreateClient();
            client.DefaultRequestHeaders.Add(AuthHelper.AuthHeaderName, header + $", Token={accessToken}");
            return client;
        }

        async Task<JsonArray> SessionsAsync(HttpClient client, string query)
            => JsonNode.Parse(await client.GetStringAsync($"/Sessions{query}", token))!.AsArray();

        recorder.Note("-- one session at a time");
        await NewUserAsync("Uno", p => p["MaxActiveSessions"] = 1);
        using (var first = await SignInAsync("Uno on the first device", "Uno", "rules-uno-1"))
        using (await SignInAsync("Uno on a second device", "Uno", "rules-uno-2"))
        using (await SignInAsync("Uno on the first device again", "Uno", "rules-uno-1"))
        {
            recorder.Note($"Uno's sessions: {(await SessionsAsync(admin, string.Empty)).Count(s => s!["UserName"]?.GetValue<string>() == "Uno")}");
            using (var response = await first!.PostAsync(new Uri("/Sessions/Logout", UriKind.Relative), null, token))
            {
                recorder.Note($"Uno signs out: {(int)response.StatusCode}");
            }

            using (await SignInAsync("Uno on the second device after signing out", "Uno", "rules-uno-2"))
            {
            }
        }

        recorder.Note("-- only some devices");
        await NewUserAsync("Dev", p =>
        {
            p["EnableAllDevices"] = false;
            p["EnabledDevices"] = new JsonArray("rules-dev-allowed");
        });
        using (await SignInAsync("Dev on the allowed device", "Dev", "rules-dev-allowed"))
        using (await SignInAsync("Dev on another device", "Dev", "rules-dev-other"))
        {
        }

        recorder.Note("-- not allowed to play media");
        await NewUserAsync("Mute", p => p["EnableMediaPlayback"] = false);
        using (var mute = await SignInAsync("Mute signs in", "Mute", "rules-mute"))
        {
            var session = (await SessionsAsync(admin, "?deviceId=rules-mute"))[0]!["Id"]!.GetValue<string>();
            using (var response = await admin.PostAsync(new Uri($"/Sessions/{session}/Playing?playCommand=PlayNow&itemIds={library.Movies[0].Id:N}", UriKind.Relative), null, token))
            {
                recorder.Note($"the administrator sends Mute a movie to play: {(int)response.StatusCode}");
            }
        }

        recorder.Note("-- playback reported without a position, and on a live stream");
        await NewUserAsync("Pat", _ => { });
        using (var pat = await SignInAsync("Pat signs in", "Pat", "rules-pat"))
        {
            var patId = JsonNode.Parse(await pat!.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
            async Task NoteUserDataAsync(Guid item, string title)
            {
                var data = JsonNode.Parse(await pat.GetStringAsync($"/Items/{item:N}?userId={patId}", token))!["UserData"]!;
                recorder.Note($"{title}: played {data["Played"]}, play count {data["PlayCount"]}, position {data["PlaybackPositionTicks"]}");
            }

            async Task ReportAsync(string title, string path, object body)
            {
                using var response = await pat.PostAsync(new Uri(path, UriKind.Relative), Body(body), token);
                recorder.Note($"{title}: {(int)response.StatusCode}");
            }

            var movie = library.Movies[1].Id;
            await ReportAsync("start", "/Sessions/Playing", new { ItemId = movie, PlaySessionId = "rules-play", PositionTicks = 0 });
            await ReportAsync("progress", "/Sessions/Playing/Progress", new { ItemId = movie, PlaySessionId = "rules-play", PositionTicks = 50000000 });
            await NoteUserDataAsync(movie, "the movie while playing");
            await ReportAsync("stop with no position", "/Sessions/Playing/Stopped", new { ItemId = movie, PlaySessionId = "rules-play" });
            await NoteUserDataAsync(movie, "the movie after stopping");
            await ReportAsync("stop with no position again", "/Sessions/Playing/Stopped", new { ItemId = movie });
            await NoteUserDataAsync(movie, "the movie after stopping again");

            var other = library.Movies[2].Id;
            await ReportAsync("start on a live stream", "/Sessions/Playing", new { ItemId = other, PlaySessionId = "rules-live-1", LiveStreamId = "rules-stream", PositionTicks = 0 });
            await ReportAsync("progress on the live stream, another play session", "/Sessions/Playing/Progress", new { ItemId = other, PlaySessionId = "rules-live-2", LiveStreamId = "rules-stream", PositionTicks = 10000000 });
            await ReportAsync("progress on the live stream, no play session", "/Sessions/Playing/Progress", new { ItemId = other, LiveStreamId = "rules-stream", PositionTicks = 20000000 });
            await ReportAsync("stop on the live stream", "/Sessions/Playing/Stopped", new { ItemId = other, PlaySessionId = "rules-live-2", LiveStreamId = "rules-stream", PositionTicks = 30000000 });
            await NoteUserDataAsync(other, "the live stream's item after stopping");
            await ReportAsync("stop with a negative position", "/Sessions/Playing/Stopped", new { ItemId = other, PositionTicks = -1 });
        }

        recorder.Note("-- a device's custom name set and cleared");
        async Task NoteDeviceNameAsync(string title)
            => recorder.Note($"{title}: {(await SessionsAsync(admin, "?deviceId=rules-pat")).Select(s => s!["DeviceName"]?.ToString()).FirstOrDefault() ?? "no session"}");
        using (var pat = await SignInAsync("Pat signs in again", "Pat", "rules-pat"))
        {
            await NoteDeviceNameAsync("reported name");
            using (await admin.PostAsync(new Uri("/Devices/Options?id=rules-pat", UriKind.Relative), Body(new { CustomName = "Pat's tablet" }), token))
            {
            }

            await NoteDeviceNameAsync("custom name");
            using (await admin.PostAsync(new Uri("/Devices/Options?id=rules-pat", UriKind.Relative), Body(new { CustomName = string.Empty }), token))
            {
            }

            await NoteDeviceNameAsync("custom name cleared");
        }

        recorder.Note("-- who sees which sessions");
        using (await admin.PostAsync(new Uri("/Auth/Keys?app=Rules", UriKind.Relative), null, token))
        {
        }

        var key = JsonNode.Parse(await admin.GetStringAsync("/Auth/Keys", token))!["Items"]!.AsArray().First(k => k!["AppName"]!.GetValue<string>() == "Rules")!["AccessToken"]!.GetValue<string>();
        using (var keyed = _factory.CreateClient())
        {
            keyed.DefaultRequestHeaders.Add(AuthHelper.AuthHeaderName, $"MediaBrowser Token=\"{key}\"");
            var all = await SessionsAsync(admin, string.Empty);
            var byKey = await SessionsAsync(keyed, string.Empty);
            recorder.Note($"sessions an API key sees, of those the administrator sees: {byKey.Count} of {all.Count}");
            recorder.Note($"sessions an API key may control for the administrator: {(await SessionsAsync(keyed, $"?controllableByUserId={JsonNode.Parse(await admin.GetStringAsync("/Users/Me", token))!["Id"]}")).Count}");
        }

        recorder.Note($"sessions controllable for an unknown user: {(await SessionsAsync(admin, "?controllableByUserId=0badc0de000040008000000000000001")).Count}");

        recorder.Verify(Suite, "flow-session-rules");
    }

    private static StringContent Body(object value) => new(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json");
}
