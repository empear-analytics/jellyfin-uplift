using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using MediaBrowser.Controller.Session;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// The checks a new session's sign-in passes through, asked of the session manager directly:
/// a request without an app, device id, device name or app version; an unknown user; a wrong
/// password, with and without the password enforced; a user found by id; a user allowed one device
/// only, signing in from another; and a user allowed one session, signing in a second time from
/// another device and again from the first. Recorded: for each request, whether a token is issued,
/// or the kind of error and its message; and whether the token issued before still works.
/// </summary>
/// <remarks>
/// A class of its own. The error messages do not reach a client over HTTP, so the session manager
/// is asked in process.
/// </remarks>
public sealed class AuthenticationGuardsAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "AuthenticationGuards";

    private readonly AcceptanceApplicationFactory _factory;

    public AuthenticationGuardsAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task AuthenticationGuards_MatchRecording()
    {
        using var admin = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, admin);
        var token = TestContext.Current.CancellationToken;
        var sessions = _factory.Services.GetRequiredService<ISessionManager>();

        async Task<string> NewUserAsync(string name)
        {
            using var created = await admin.PostAsync(new Uri("/Users/New", UriKind.Relative), new StringContent(JsonSerializer.Serialize(new { Name = name, Password = name + "-secret" }), Encoding.UTF8, "application/json"), token);
            return JsonNode.Parse(await created.Content.ReadAsStringAsync(token))!["Id"]!.GetValue<string>();
        }

        async Task PolicyAsync(string userId, Action<JsonObject> change)
        {
            var policy = JsonNode.Parse(await admin.GetStringAsync($"/Users/{userId}", token))!["Policy"]!.AsObject();
            change(policy);
            using var response = await admin.PostAsync(new Uri($"/Users/{userId}/Policy", UriKind.Relative), new StringContent(policy.ToJsonString(), Encoding.UTF8, "application/json"), token);
            response.EnsureSuccessStatusCode();
        }

        var gale = await NewUserAsync("Gale");
        var hana = await NewUserAsync("Hana");
        var ivo = await NewUserAsync("Ivo");
        await PolicyAsync(hana, p =>
        {
            p["EnableAllDevices"] = false;
            p["EnabledDevices"] = new JsonArray("guard-hana");
        });
        await PolicyAsync(ivo, p => p["MaxActiveSessions"] = 1);

        static AuthenticationRequest Request(string user, string device, string? password = null) => new()
        {
            App = "Guard Client",
            AppVersion = "1.0",
            DeviceId = device,
            DeviceName = device + " name",
            Username = user,
            Password = password ?? user + "-secret",
            RemoteEndPoint = "127.0.0.1"
        };

        async Task<string?> TryAsync(string label, AuthenticationRequest request, bool enforcePassword = true)
        {
            try
            {
                var result = enforcePassword ? await sessions.AuthenticateNewSession(request) : await sessions.AuthenticateDirect(request);
                recorder.Note($"{label}: token issued for {result.User.Name}");
                return result.AccessToken;
            }
            catch (Exception e)
            {
                var message = e is ArgumentException argument ? $"parameter {argument.ParamName}" : e.Message;
                recorder.Note($"{label}: {e.GetType().Name}, {message}");
                return null;
            }
        }

        async Task<string> WorksAsync(string? accessToken)
        {
            if (accessToken is null)
            {
                return "no token";
            }

            using var client = _factory.CreateClient();
            client.DefaultRequestHeaders.Add(AuthHelper.AuthHeaderName, $"MediaBrowser Client=\"Guard Client\", DeviceId=\"guard-check\", Device=\"check\", Version=\"1.0\", Token={accessToken}");
            using var response = await client.GetAsync(new Uri("/Users/Me", UriKind.Relative), token);
            return response.StatusCode == HttpStatusCode.OK ? "works" : $"{(int)response.StatusCode}";
        }

        recorder.Note("-- requests that leave something out");
        var missing = Request("Gale", "guard-gale");
        missing.App = string.Empty;
        await TryAsync("no app", missing);
        missing = Request("Gale", "guard-gale");
        missing.DeviceId = string.Empty;
        await TryAsync("no device id", missing);
        missing = Request("Gale", "guard-gale");
        missing.DeviceName = string.Empty;
        await TryAsync("no device name", missing);
        missing = Request("Gale", "guard-gale");
        missing.AppVersion = string.Empty;
        await TryAsync("no app version", missing);

        recorder.Note("-- who signs in");
        await TryAsync("an unknown user", Request("Nobody", "guard-nobody"));
        await TryAsync("Gale, wrong password", Request("Gale", "guard-gale", "wrong"));
        await TryAsync("Gale, wrong password, not enforced", Request("Gale", "guard-gale", "wrong"), enforcePassword: false);
        var byId = Request("someone else", "guard-gale-id");
        byId.UserId = Guid.Parse(gale);
        await TryAsync("Gale by id, under another name, not enforced", byId, enforcePassword: false);
        await TryAsync("Hana from her own device", Request("Hana", "guard-hana"));
        await TryAsync("Hana from another device", Request("Hana", "guard-elsewhere"));

        recorder.Note("-- Ivo may have one session");
        var first = await TryAsync("Ivo on his phone", Request("Ivo", "guard-ivo-phone"));
        await TryAsync("Ivo on his tablet", Request("Ivo", "guard-ivo-tablet"));
        recorder.Note($"the phone's token: {await WorksAsync(first)}");
        await TryAsync("Ivo on his phone again", Request("Ivo", "guard-ivo-phone"));

        recorder.Note("-- Gale signs in twice on one device");
        var galeFirst = await TryAsync("Gale on her laptop", Request("Gale", "guard-gale-laptop"));
        var galeSecond = await TryAsync("Gale on her laptop again", Request("Gale", "guard-gale-laptop"));
        recorder.Note($"the first token: {await WorksAsync(galeFirst)}; the second: {await WorksAsync(galeSecond)}");

        recorder.Verify(Suite, "flow-authentication-guards");
    }
}
