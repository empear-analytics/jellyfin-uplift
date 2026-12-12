using System;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// A whole quick connect sign-in: a device starts a request, polls it, the administrator
/// authorizes its code, the device polls again and signs in with its secret; the code authorized
/// again; a code authorized by another user, for that user and for
/// the administrator; and every step while quick connect is switched off.
/// </summary>
/// <remarks>
/// Codes, secrets and tokens differ in every run and are not recorded.
/// </remarks>
public sealed class QuickConnectFlowAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "QuickConnectFlow";

    private const string DeviceHeader = "MediaBrowser Client=\"Jellyfin Acceptance\", DeviceId=\"quick-connect-device\", Device=\"Quick Phone\", Version=\"10.8.0\"";

    private readonly AcceptanceApplicationFactory _factory;

    public QuickConnectFlowAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task QuickConnectFlow_MatchRecording()
    {
        using var admin = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, admin);
        var token = TestContext.Current.CancellationToken;
        var adminId = JsonNode.Parse(await admin.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        using var device = _factory.CreateClient();
        device.DefaultRequestHeaders.Add(AuthHelper.AuthHeaderName, DeviceHeader);

        async Task<(int Status, JsonNode? Body)> SendAsync(HttpClient client, HttpMethod method, string path, string? json = null)
        {
            using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
            if (json is not null)
            {
                request.Content = new StringContent(json, Encoding.UTF8, "application/json");
            }

            using var response = await client.SendAsync(request, token);
            var text = await response.Content.ReadAsStringAsync(token);
            JsonNode? body = null;
            if (text.Length > 0 && (text[0] == '{' || text[0] == '[' || text == "true" || text == "false"))
            {
                body = JsonNode.Parse(text);
            }

            return ((int)response.StatusCode, body);
        }

        string Request(JsonNode? body)
            => body is JsonObject o && o["Secret"] is not null
                ? $"authenticated {o["Authenticated"]}, device {o["DeviceName"]}, app {o["AppName"]} {o["AppVersion"]}, code of {o["Code"]?.GetValue<string>().Length} digits"
                : body?.ToJsonString() ?? "-";

        async Task<string> NewUserAsync(string name)
        {
            var (_, created) = await SendAsync(admin, HttpMethod.Post, "/Users/New", $$"""{"Name":"{{name}}","Password":"secret"}""");
            return created!["Id"]!.GetValue<string>();
        }

        // The device's request, polled, authorized by the administrator and used to sign in.
        var (status, started) = await SendAsync(device, HttpMethod.Post, "/QuickConnect/Initiate");
        recorder.Note($"device starts a request: {status}, {Request(started)}");
        var secret = started?["Secret"]?.GetValue<string>() ?? string.Empty;
        var code = started?["Code"]?.GetValue<string>() ?? string.Empty;
        (status, var polled) = await SendAsync(device, HttpMethod.Get, $"/QuickConnect/Connect?secret={secret}");
        recorder.Note($"device polls: {status}, {Request(polled)}");
        (status, var signIn) = await SendAsync(device, HttpMethod.Post, "/Users/AuthenticateWithQuickConnect", $$"""{"Secret":"{{secret}}"}""");
        recorder.Note($"device signs in before the code is authorized: {status}");
        (status, var authorized) = await SendAsync(admin, HttpMethod.Post, $"/QuickConnect/Authorize?code={code}");
        recorder.Note($"administrator authorizes the code: {status}, {authorized?.ToJsonString() ?? "-"}");
        (status, polled) = await SendAsync(device, HttpMethod.Get, $"/QuickConnect/Connect?secret={secret}");
        recorder.Note($"device polls again: {status}, {Request(polled)}");
        (status, authorized) = await SendAsync(admin, HttpMethod.Post, $"/QuickConnect/Authorize?code={code}");
        recorder.Note($"administrator authorizes the code again: {status}");
        (status, signIn) = await SendAsync(device, HttpMethod.Post, "/Users/AuthenticateWithQuickConnect", $$"""{"Secret":"{{secret}}"}""");
        recorder.Note($"device signs in: {status}, as {(signIn?["User"]?["Id"]?.GetValue<string>() == adminId ? "the administrator" : "someone else")}, token {(signIn?["AccessToken"] is null ? "no" : "yes")}, session device {signIn?["SessionInfo"]?["DeviceName"]?.ToString() ?? "-"}");
        if (signIn?["AccessToken"]?.GetValue<string>() is { } accessToken)
        {
            using var signedIn = _factory.CreateClient();
            signedIn.DefaultRequestHeaders.Add(AuthHelper.AuthHeaderName, DeviceHeader + $", Token={accessToken}");
            var (meStatus, me) = await SendAsync(signedIn, HttpMethod.Get, "/Users/Me");
            recorder.Note($"device with its token asks who it is: {meStatus}, {(me?["Id"]?.GetValue<string>() == adminId ? "the administrator" : "someone else")}");
        }

        // A code authorized by a user who is not an administrator.
        var otherId = await NewUserAsync("Quick Other");
        using var other = _factory.CreateClient();
        other.DefaultRequestHeaders.Add(AuthHelper.AuthHeaderName, "MediaBrowser Client=\"Jellyfin Acceptance\", DeviceId=\"quick-other\", Device=\"Other\", Version=\"10.8.0\"");
        var (_, otherAuth) = await SendAsync(other, HttpMethod.Post, "/Users/AuthenticateByName", """{"Username":"Quick Other","Pw":"secret"}""");
        other.DefaultRequestHeaders.Remove(AuthHelper.AuthHeaderName);
        other.DefaultRequestHeaders.Add(AuthHelper.AuthHeaderName, $"MediaBrowser Client=\"Jellyfin Acceptance\", DeviceId=\"quick-other\", Device=\"Other\", Version=\"10.8.0\", Token={otherAuth!["AccessToken"]}");
        foreach (var (title, query) in new[] { ("for themselves", string.Empty), ("for the administrator", $"&userId={adminId}") })
        {
            (status, started) = await SendAsync(device, HttpMethod.Post, "/QuickConnect/Initiate");
            var otherCode = started?["Code"]?.GetValue<string>() ?? string.Empty;
            var otherSecret = started?["Secret"]?.GetValue<string>() ?? string.Empty;
            (status, authorized) = await SendAsync(other, HttpMethod.Post, $"/QuickConnect/Authorize?code={otherCode}{query}");
            recorder.Note($"another user authorizes a code {title}: {status}, {authorized?.ToJsonString() ?? "-"}");
            (status, signIn) = await SendAsync(device, HttpMethod.Post, "/Users/AuthenticateWithQuickConnect", $$"""{"Secret":"{{otherSecret}}"}""");
            var who = signIn?["User"]?["Id"]?.GetValue<string>();
            recorder.Note($"  device signs in with it: {status}, as {(who is null ? "-" : who == otherId ? "the other user" : who == adminId ? "the administrator" : "someone else")}");
        }

        (status, authorized) = await SendAsync(admin, HttpMethod.Post, "/QuickConnect/Authorize?code=nosuch");
        recorder.Note($"administrator authorizes an unknown code: {status}");

        // Switched off.
        var configuration = JsonNode.Parse(await admin.GetStringAsync("/System/Configuration", token))!;
        configuration["QuickConnectAvailable"] = false;
        (status, _) = await SendAsync(admin, HttpMethod.Post, "/System/Configuration", configuration.ToJsonString());
        recorder.Note($"quick connect switched off: {status}");
        (status, var enabled) = await SendAsync(device, HttpMethod.Get, "/QuickConnect/Enabled");
        recorder.Note($"  enabled: {status}, {enabled?.ToJsonString() ?? "-"}");
        (status, _) = await SendAsync(device, HttpMethod.Post, "/QuickConnect/Initiate");
        recorder.Note($"  device starts a request: {status}");
        (status, _) = await SendAsync(device, HttpMethod.Get, $"/QuickConnect/Connect?secret={secret}");
        recorder.Note($"  device polls: {status}");
        (status, _) = await SendAsync(admin, HttpMethod.Post, $"/QuickConnect/Authorize?code={code}");
        recorder.Note($"  administrator authorizes: {status}");
        (status, _) = await SendAsync(device, HttpMethod.Post, "/Users/AuthenticateWithQuickConnect", $$"""{"Secret":"{{secret}}"}""");
        recorder.Note($"  device signs in: {status}");
        configuration["QuickConnectAvailable"] = true;
        await SendAsync(admin, HttpMethod.Post, "/System/Configuration", configuration.ToJsonString());

        recorder.Verify(Suite, "flow-quick-connect");
    }
}
