using System;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Acceptance tests for the rules on user accounts: valid and taken names, renaming, access
/// schedules and disabled users at sign-in, the password reset provider of a user, and the last
/// administrator, who cannot be deleted.
/// </summary>
/// <remarks>
/// A class of its own, so its users do not show in other recordings. The access schedules used
/// either never or always allow access, so the recording does not depend on the time of day.
/// Set JELLYFIN_ACCEPTANCE_RECORD=1 to (re)record.
/// </remarks>
[TestCaseOrderer(typeof(OrdinalTestCaseOrderer))]
public sealed class AccountRuleAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "AccountRules";
    private const string Header = "MediaBrowser Client=\"Jellyfin.Server%20Integration%20Tests\", DeviceId=\"account-rules\", Device=\"Rules\", Version=\"10.8.0\"";

    private readonly AcceptanceApplicationFactory _factory;

    public AccountRuleAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task AccountRules_MatchRecording()
    {
        using var admin = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, admin);
        var adminId = JsonNode.Parse(await admin.GetStringAsync("/Users/Me", TestContext.Current.CancellationToken))!["Id"]!.GetValue<string>();

        recorder.Note("-- names");
        var rule = Id(await recorder.SendAsync(HttpMethod.Post, "/Users/New", Json(new { Name = "Rule User", Password = "rule-secret" })));
        var other = Id(await recorder.SendAsync(HttpMethod.Post, "/Users/New", Json(new { Name = "Other User", Password = "other-secret" })));
        await recorder.SendAsync(HttpMethod.Post, "/Users/New", Json(new { Name = "Rule User", Password = "x" }));
        await recorder.SendAsync(HttpMethod.Post, "/Users/New", Json(new { Name = "rule user", Password = "x" }));
        await recorder.SendAsync(HttpMethod.Post, "/Users/New", Json(new { Name = "bad/name", Password = "x" }));
        await recorder.SendAsync(HttpMethod.Post, "/Users/New", Json(new { Name = " ", Password = "x" }));
        await recorder.SendAsync(HttpMethod.Post, "/Users/New", Json(new { Name = "Ünïcode-Nämé_1 'ok'.", Password = "x" }));

        recorder.Note("-- renaming");
        async Task Rename(string id, string name)
        {
            var user = JsonNode.Parse(await admin.GetStringAsync($"/Users/{id}", TestContext.Current.CancellationToken))!.AsObject();
            user["Name"] = name;
            await recorder.SendAsync(HttpMethod.Post, $"/Users?userId={id}", user.ToJsonString());
        }

        await Rename(rule, "Rule User Renamed");
        await Rename(rule, "Other User");
        await Rename(rule, "OTHER USER");
        await Rename(rule, "bad\\name");
        await Rename(rule, "Rule User");
        await recorder.SendAsync(HttpMethod.Get, "/Users/Public");

        recorder.Note("-- access schedules and disabled users at sign-in");
        async Task Policy(string id, Action<JsonObject> change)
        {
            var policy = JsonNode.Parse(await admin.GetStringAsync($"/Users/{id}", TestContext.Current.CancellationToken))!["Policy"]!.AsObject();
            change(policy);
            await recorder.SendAsync(HttpMethod.Post, $"/Users/{id}/Policy", policy.ToJsonString());
        }

        async Task SignIn(string name, string password)
        {
            using var anonymous = _factory.CreateClient();
            anonymous.DefaultRequestHeaders.Add(AuthHelper.AuthHeaderName, Header);
            recorder.SwitchTo(anonymous, "nobody");
            var body = await recorder.SendAsync(HttpMethod.Post, "/Users/AuthenticateByName", Json(new { Username = name, Pw = password }));
            recorder.SwitchTo(admin, "administrator");
        }

        await Policy(rule, p => p["AccessSchedules"] = new JsonArray(new JsonObject { ["DayOfWeek"] = "Everyday", ["StartHour"] = 24, ["EndHour"] = 24 }));
        await SignIn("Rule User", "rule-secret");
        await Policy(rule, p => p["AccessSchedules"] = new JsonArray(
            new JsonObject { ["DayOfWeek"] = "Everyday", ["StartHour"] = 24, ["EndHour"] = 24 },
            new JsonObject { ["DayOfWeek"] = "Everyday", ["StartHour"] = 0, ["EndHour"] = 24 }));
        await SignIn("Rule User", "rule-secret");
        await Policy(rule, p =>
        {
            p["AccessSchedules"] = new JsonArray();
            p["IsDisabled"] = true;
        });
        await SignIn("Rule User", "rule-secret");
        await Policy(rule, p =>
        {
            p["IsDisabled"] = false;
            p["IsHidden"] = true;
            p["LoginAttemptsBeforeLockout"] = 2;
        });
        await SignIn("Rule User", "wrong");
        await SignIn("Rule User", "wrong");
        await SignIn("Rule User", "rule-secret");
        await recorder.SendAsync(HttpMethod.Get, "/Users/Public");
        await recorder.SendAsync(HttpMethod.Get, $"/Users/{rule}");

        recorder.Note("-- the password reset provider of a user");
        await Policy(other, p => p["PasswordResetProviderId"] = "No.Such.Provider");
        await recorder.SendAsync(HttpMethod.Post, "/Users/ForgotPassword", Json(new { EnteredUsername = "Other User" }));
        await Policy(other, p => p["PasswordResetProviderId"] = "Jellyfin.Server.Implementations.Users.DefaultPasswordResetProvider");
        await recorder.SendAsync(HttpMethod.Post, "/Users/ForgotPassword", Json(new { EnteredUsername = "Other User" }));
        await recorder.SendAsync(HttpMethod.Post, "/Users/ForgotPassword/Pin", Json(new { Pin = "00000000" }));

        recorder.Note("-- passwords and deleting");
        await recorder.SendAsync(HttpMethod.Post, $"/Users/{adminId}/Password", Json(new { CurrentPw = string.Empty, NewPw = string.Empty }));
        await recorder.SendAsync(HttpMethod.Post, $"/Users/{other}/Password", Json(new { ResetPassword = true }));
        await SignIn("Other User", string.Empty);
        await recorder.SendAsync(HttpMethod.Delete, $"/Users/{Guid.NewGuid():N}");
        await recorder.SendAsync(HttpMethod.Delete, $"/Users/{rule}");
        await recorder.SendAsync(HttpMethod.Delete, $"/Users/{other}");
        await recorder.SendAsync(HttpMethod.Get, "/Users");

        recorder.Note("-- the last administrator cannot be deleted, but the attempt signs them out");
        await recorder.SendAsync(HttpMethod.Delete, $"/Users/{adminId}");
        await recorder.SendAsync(HttpMethod.Get, "/Users");

        recorder.Verify(Suite, "flow-account-rules");
    }

    private static string Json(object value) => JsonSerializer.Serialize(value);

    private static string Id(string json) => JsonNode.Parse(json)!["Id"]!.GetValue<string>();
}
