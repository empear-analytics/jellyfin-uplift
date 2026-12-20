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
/// The name a session carries when its device signs in again under another name: before and
/// after the administrator names the device, after the name is cleared, for a device named before
/// it ever signed in, and for a device that sends an empty name; and whether the session shows the
/// user's picture once the user has one.
/// </summary>
/// <remarks>
/// Each sign-in is a new AuthenticateByName from the same device, so the server sees the name
/// the device sends; a request with an existing token keeps the name it was signed in with.
/// </remarks>
public sealed class SessionNamesAcceptanceTests : IClassFixture<SessionNamesAcceptanceTests.SessionNamesFactory>
{
    private const string Suite = "SessionNames";

    private const string Client = "Names Client";

    // A 1x1 PNG.
    private const string Png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==";

    private readonly SessionNamesFactory _factory;

    public SessionNamesAcceptanceTests(SessionNamesFactory factory)
    {
        _factory = factory;
    }

    private static StringContent Body(object value) => new(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json");

    private static string Header(string deviceId, string device) => $"MediaBrowser Client=\"{Client}\", DeviceId=\"{deviceId}\", Device=\"{Uri.EscapeDataString(device)}\", Version=\"10.8.0\"";

    [Fact]
    public async Task SessionNames_MatchRecording()
    {
        using var admin = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, admin);
        var token = TestContext.Current.CancellationToken;

        using (var created = await admin.PostAsync(new Uri("/Users/New", UriKind.Relative), Body(new { Name = "Jo", Password = "jo-secret" }), token))
        {
            recorder.Note($"Jo created: {(int)created.StatusCode}");
        }

        var jo = JsonNode.Parse(await admin.GetStringAsync("/Users", token))!.AsArray().First(u => u!["Name"]!.GetValue<string>() == "Jo")!["Id"]!.GetValue<string>();

        await SignInAsync("names-phone", "Phone A");
        await SignInAsync("names-phone", "Phone B");
        await NameAsync("names-phone", "Kitchen");
        await SignInAsync("names-phone", "Phone C");
        await NameAsync("names-phone", string.Empty);
        await SignInAsync("names-phone", "Phone D");

        await NameAsync("names-tablet", "Den");
        await SignInAsync("names-tablet", "Tablet");
        await SignInAsync("names-tablet", "Tablet Two");

        await SignInAsync("names-blank", string.Empty);

        using (var image = new StringContent(Png, Encoding.ASCII, "image/png"))
        using (var uploaded = await admin.PostAsync(new Uri($"/UserImage?userId={jo}", UriKind.Relative), image, token))
        {
            recorder.Note($"-- Jo's picture uploaded: {(int)uploaded.StatusCode}");
        }

        await SignInAsync("names-phone", "Phone E");

        recorder.Verify(Suite, "session-names");

        async Task SignInAsync(string deviceId, string device)
        {
            using var anonymous = _factory.CreateClient();
            anonymous.DefaultRequestHeaders.Add(AuthHelper.AuthHeaderName, Header(deviceId, device));
            using var signedIn = await anonymous.PostAsync(new Uri("/Users/AuthenticateByName", UriKind.Relative), Body(new { Username = "Jo", Pw = "jo-secret" }), token);
            if (!signedIn.IsSuccessStatusCode)
            {
                recorder.Note($"{deviceId} signs in as \"{device}\": {(int)signedIn.StatusCode}");
                return;
            }

            await ShowAsync($"{deviceId} signs in as \"{device}\"", deviceId);
        }

        async Task NameAsync(string deviceId, string name)
        {
            using var response = await admin.PostAsync(new Uri($"/Devices/Options?id={deviceId}", UriKind.Relative), Body(new { CustomName = name }), token);
            await ShowAsync($"the administrator names {deviceId} \"{name}\" ({(int)response.StatusCode})", deviceId);
        }

        async Task ShowAsync(string title, string deviceId)
        {
            var sessions = JsonNode.Parse(await admin.GetStringAsync($"/Sessions?deviceId={deviceId}", token))!.AsArray().OfType<JsonObject>().ToList();
            var described = sessions.Select(s => $"\"{s["DeviceName"]}\" custom {s["HasCustomDeviceName"]}, user {s["UserName"] ?? "-"}, picture {(s["UserPrimaryImageTag"] is null ? "no" : "yes")}");
            recorder.Note($"{title}: [{string.Join("; ", described)}]");
        }
    }

#pragma warning disable CA1034 // Nested types should not be visible: the fixture belongs to this suite alone.
    /// <summary>
    /// The acceptance server of this suite alone, as it adds a user and names devices.
    /// </summary>
    public sealed class SessionNamesFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034
}
