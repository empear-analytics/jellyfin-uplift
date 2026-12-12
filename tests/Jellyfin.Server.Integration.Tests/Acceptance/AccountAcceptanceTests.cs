using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Acceptance tests for accounts over HTTP: users and their passwords, policies and settings,
/// signing in, what a user who is not an administrator may do, API keys, devices, Quick Connect
/// and the password reset.
/// </summary>
/// <remarks>
/// A class of its own, so the users it creates do not show in other recordings. Access tokens
/// are numbered like ids. Set JELLYFIN_ACCEPTANCE_RECORD=1 to (re)record.
/// </remarks>
[TestCaseOrderer(typeof(OrdinalTestCaseOrderer))]
public sealed class AccountAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "Accounts";

    private readonly AcceptanceApplicationFactory _factory;

    public AccountAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task UserLifecycle_MatchesRecording()
    {
        using var admin = await _factory.CreateAuthenticatedClientAsync();
        using var anonymous = Anonymous();
        var recorder = new HttpRecorder(_factory, admin);

        await recorder.SendAsync(HttpMethod.Get, "/Users");
        await recorder.SendAsync(HttpMethod.Get, "/Users/Me");
        var created = await recorder.SendAsync(HttpMethod.Post, "/Users/New", """{"Name":"Ada","Password":"first-secret"}""");
        var ada = Property(created, "Id");
        await recorder.SendAsync(HttpMethod.Post, "/Users/New", """{"Name":"Ada","Password":"again"}""");
        await recorder.SendAsync(HttpMethod.Post, "/Users/New", """{"Name":""}""");
        await recorder.SendAsync(HttpMethod.Get, $"/Users/{ada}");
        await recorder.SendAsync(HttpMethod.Get, "/Users?isHidden=false&isDisabled=false");

        recorder.SwitchTo(anonymous, "anonymous");
        await recorder.SendAsync(HttpMethod.Get, "/Users/Public");
        await recorder.SendAsync(HttpMethod.Post, "/Users/AuthenticateByName", """{"Username":"Ada","Pw":"wrong"}""");
        await recorder.SendAsync(HttpMethod.Post, "/Users/AuthenticateByName", """{"Username":"Nobody","Pw":"x"}""");
        var signedIn = await recorder.SendAsync(HttpMethod.Post, "/Users/AuthenticateByName", """{"Username":"Ada","Pw":"first-secret"}""");
        await recorder.SendAsync(HttpMethod.Get, "/Users/Me");

        using var user = WithToken(Property(signedIn, "AccessToken"));
        recorder.SwitchTo(user, "Ada");
        await recorder.SendAsync(HttpMethod.Get, "/Users/Me");
        await recorder.SendAsync(HttpMethod.Get, "/Users");
        await recorder.SendAsync(HttpMethod.Get, $"/Users/{ada}");
        await recorder.SendAsync(HttpMethod.Post, $"/Users/Password?userId={ada}", """{"CurrentPw":"wrong","NewPw":"second-secret"}""");
        await recorder.SendAsync(HttpMethod.Post, "/Users/Password", """{"CurrentPw":"first-secret","NewPw":"second-secret"}""");
        await recorder.SendAsync(HttpMethod.Post, $"/Users/Configuration?userId={ada}", """{"PlayDefaultAudioTrack":false,"SubtitleLanguagePreference":"swe","DisplayMissingEpisodes":true,"GroupedFolders":[],"SubtitleMode":"Always","OrderedViews":[],"LatestItemsExcludes":[],"MyMediaExcludes":[],"HidePlayedInLatest":false,"RememberAudioSelections":true,"RememberSubtitleSelections":true,"EnableNextEpisodeAutoPlay":false}""");
        await recorder.SendAsync(HttpMethod.Post, "/Auth/Keys?app=Sneaky");
        await recorder.SendAsync(HttpMethod.Get, "/Devices");

        recorder.SwitchTo(anonymous, "anonymous");
        await recorder.SendAsync(HttpMethod.Post, "/Users/AuthenticateByName", """{"Username":"Ada","Pw":"first-secret"}""");
        await recorder.SendAsync(HttpMethod.Post, "/Users/AuthenticateByName", """{"Username":"Ada","Pw":"second-secret"}""");

        recorder.SwitchTo(admin, "administrator");
        var adaJson = await recorder.SendAsync(HttpMethod.Get, $"/Users/{ada}");
        var policy = JsonNode.Parse(adaJson)!["Policy"]!.AsObject();
        policy["EnableLiveTvAccess"] = false;
        policy["EnableAllFolders"] = false;
        policy["EnabledFolders"] = new JsonArray();
        policy["MaxParentalRating"] = 10;
        policy["BlockedTags"] = new JsonArray("tag1");
        policy["IsHidden"] = true;
        await recorder.SendAsync(HttpMethod.Post, $"/Users/{ada}/Policy", policy.ToJsonString());
        policy["IsAdministrator"] = false;
        policy["AuthenticationProviderId"] = string.Empty;
        await recorder.SendAsync(HttpMethod.Post, $"/Users/{ada}/Policy", policy.ToJsonString());
        await recorder.SendAsync(HttpMethod.Get, "/Users/Public");
        var renamed = JsonNode.Parse(adaJson)!.AsObject();
        renamed["Name"] = "Ada Lovelace";
        await recorder.SendAsync(HttpMethod.Post, $"/Users?userId={ada}", renamed.ToJsonString());
        await recorder.SendAsync(HttpMethod.Get, $"/Users/{ada}");
        await recorder.SendAsync(HttpMethod.Post, $"/Users/{ada}", adaJson);
        await recorder.SendAsync(HttpMethod.Post, $"/Users/{ada}/Configuration", """{"DisplayMissingEpisodes":false}""");
        await recorder.SendAsync(HttpMethod.Post, $"/Users/{ada}/Password", """{"ResetPassword":true}""");
        await recorder.SendAsync(HttpMethod.Get, $"/Users/{ada}");

        recorder.SwitchTo(user, "Ada, after the reset");
        await recorder.SendAsync(HttpMethod.Get, "/Users/Me");

        recorder.SwitchTo(admin, "administrator");
        var adminId = Property(await recorder.SendAsync(HttpMethod.Get, "/Users/Me"), "Id");
        await recorder.SendAsync(HttpMethod.Post, $"/Users/{adminId}/Policy", """{"IsAdministrator":false,"AuthenticationProviderId":"x","PasswordResetProviderId":"y"}""");
        await recorder.SendAsync(HttpMethod.Delete, $"/Users/{ada}");
        await recorder.SendAsync(HttpMethod.Get, $"/Users/{ada}");
        await recorder.SendAsync(HttpMethod.Delete, $"/Users/{ada}");
        await recorder.SendAsync(HttpMethod.Get, "/Users");

        recorder.Verify(Suite, "flow-user-lifecycle");
    }

    [Fact]
    public async Task KeysDevicesAndQuickConnect_MatchRecording()
    {
        using var admin = await _factory.CreateAuthenticatedClientAsync();
        using var anonymous = Anonymous();
        var recorder = new HttpRecorder(_factory, admin);

        await recorder.SendAsync(HttpMethod.Get, "/Auth/Keys");
        await recorder.SendAsync(HttpMethod.Post, "/Auth/Keys?app=Acceptance");
        var keys = await recorder.SendAsync(HttpMethod.Get, "/Auth/Keys");
        var key = JsonNode.Parse(keys)!["Items"]!.AsArray()
            .Select(k => k!["AccessToken"]!.GetValue<string>())
            .Single();
        using (var withKey = WithToken(key))
        {
            recorder.SwitchTo(withKey, "API key");
            await recorder.SendAsync(HttpMethod.Get, "/System/Info/Public");
            await recorder.SendAsync(HttpMethod.Get, "/Auth/Keys");
            recorder.SwitchTo(admin, "administrator");
        }

        await recorder.SendAsync(HttpMethod.Delete, $"/Auth/Keys/{key}");
        await recorder.SendAsync(HttpMethod.Get, "/Auth/Keys");

        await recorder.SendAsync(HttpMethod.Get, "/Devices");
        await recorder.SendAsync(HttpMethod.Get, "/Devices/Info?id=69420");
        await recorder.SendAsync(HttpMethod.Get, "/Devices/Info?id=nosuch");
        await recorder.SendAsync(HttpMethod.Get, "/Devices/Options?id=69420");
        await recorder.SendAsync(HttpMethod.Post, "/Devices/Options?id=69420", """{"CustomName":"Acceptance device"}""");
        await recorder.SendAsync(HttpMethod.Get, "/Devices/Info?id=69420");
        await recorder.SendAsync(HttpMethod.Delete, "/Devices?id=nosuch");

        await recorder.SendAsync(HttpMethod.Get, "/QuickConnect/Enabled");
        recorder.SwitchTo(anonymous, "anonymous");
        await recorder.SendAsync(HttpMethod.Post, "/QuickConnect/Initiate");
        await recorder.SendAsync(HttpMethod.Get, "/QuickConnect/Connect?secret=nosuch");
        await recorder.SendAsync(HttpMethod.Post, "/Users/AuthenticateWithQuickConnect", """{"Secret":"nosuch"}""");
        await recorder.SendAsync(HttpMethod.Post, "/Users/ForgotPassword", """{"EnteredUsername":"Nobody"}""");
        await recorder.SendAsync(HttpMethod.Post, "/Users/ForgotPassword/Pin", """{"Pin":"0000"}""");
        recorder.SwitchTo(admin, "administrator");
        await recorder.SendAsync(HttpMethod.Post, "/QuickConnect/Authorize?code=000000");

        recorder.Verify(Suite, "flow-keys-devices-quick-connect");
    }

    private static string Property(string json, string name)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.GetProperty(name).GetString() ?? string.Empty;
    }

    private HttpClient Anonymous()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(AuthHelper.AuthHeaderName, AuthHelper.DummyAuthHeader);
        return client;
    }

    private HttpClient WithToken(string token)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.AddAuthHeader(token);
        return client;
    }
}
