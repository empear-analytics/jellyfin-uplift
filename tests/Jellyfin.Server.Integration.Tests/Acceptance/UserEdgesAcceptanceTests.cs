using System;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using MediaBrowser.Controller.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// The edges of the user routes: the public users before the startup wizard is done; the old way
/// to log in by user id, for a user that does not exist and for one that does; quick connect with a
/// secret nobody asked for; a password reset pin nobody was given; changing the password, the user,
/// the policy and the configuration of a user that does not exist, and of another user as a user
/// who is not an administrator; disabling an administrator; and the current user for an API key and
/// for a user that was deleted. Recorded: each request and response, and for the log-ins only
/// their status.
/// </summary>
/// <remarks>
/// The administrator's name comes from the machine, so the public users are recorded without it.
/// Log-ins and the API key are made without the recorder, so that no token is recorded.
/// </remarks>
public sealed class UserEdgesAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "UserEdges";

    private readonly AcceptanceApplicationFactory _factory;

    public UserEdgesAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task UserEdges_MatchRecording()
    {
        var library = await AcceptanceLibrary.GetAsync(_factory);
        using var admin = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, admin);
        var token = TestContext.Current.CancellationToken;
        var adminId = library.UserId.ToString("N");
        var nobody = "0badc0de00004000800000000000beef";

        recorder.Note("-- the users");
        var plainId = await NewUserAsync(recorder, "Plain Edge");
        var goneId = await NewUserAsync(recorder, "Gone Edge");
        var adminName = JsonNode.Parse(await admin.GetStringAsync($"/Users/{adminId}", token))!["Name"]!.GetValue<string>();

        recorder.Note("-- the public users before the startup wizard is done");
        var configuration = _factory.Services.GetRequiredService<IServerConfigurationManager>().Configuration;
        var wizardDone = configuration.IsStartupWizardCompleted;
        try
        {
            configuration.IsStartupWizardCompleted = false;
            await ShowPublicUsersAsync("wizard not done");
        }
        finally
        {
            configuration.IsStartupWizardCompleted = wizardDone;
        }

        await ShowPublicUsersAsync("wizard done");

        recorder.Note("-- the old way to log in, by user id");
        using (var anonymous = Anonymous("old-login"))
        {
            recorder.SwitchTo(anonymous, "nobody logged in");
            await recorder.SendAsync(HttpMethod.Post, $"/Users/{nobody}/Authenticate?pw=edge-secret");
            using (var wrong = await anonymous.PostAsync(new Uri($"/Users/{plainId}/Authenticate?pw=wrong", UriKind.Relative), null, token))
            {
                recorder.Note($"known user, wrong password: {(int)wrong.StatusCode}");
            }

            using (var right = await anonymous.PostAsync(new Uri($"/Users/{plainId}/Authenticate?pw=edge-secret", UriKind.Relative), null, token))
            {
                var body = right.IsSuccessStatusCode ? JsonNode.Parse(await right.Content.ReadAsStringAsync(token)) : null;
                recorder.Note($"known user, right password: {(int)right.StatusCode}, a token: {!string.IsNullOrEmpty(body?["AccessToken"]?.GetValue<string>())}, user: {body?["User"]?["Name"]}");
            }

            recorder.Note("-- quick connect and a reset pin nobody asked for");
            await recorder.SendAsync(HttpMethod.Post, "/Users/AuthenticateWithQuickConnect", JsonSerializer.Serialize(new { Secret = "no-such-secret" }));
            await recorder.SendAsync(HttpMethod.Post, "/Users/ForgotPassword/Pin", JsonSerializer.Serialize(new { Pin = "00000000" }));
            recorder.SwitchTo(admin, "administrator");
        }

        recorder.Note("-- a user that does not exist");
        var user = JsonNode.Parse(await admin.GetStringAsync($"/Users/{plainId}", token))!.AsObject();
        await recorder.SendAsync(HttpMethod.Post, $"/Users/Password?userId={nobody}", JsonSerializer.Serialize(new { CurrentPw = "x", NewPw = "y" }));
        await recorder.SendAsync(HttpMethod.Post, $"/Users?userId={nobody}", user.ToJsonString());
        await recorder.SendAsync(HttpMethod.Post, $"/Users/{nobody}/Policy", user["Policy"]!.ToJsonString());
        await recorder.SendAsync(HttpMethod.Post, $"/Users/Configuration?userId={nobody}", user["Configuration"]!.ToJsonString());

        recorder.Note("-- disabling an administrator");
        var adminPolicy = JsonNode.Parse(await admin.GetStringAsync($"/Users/{adminId}", token))!["Policy"]!.AsObject();
        adminPolicy["IsDisabled"] = true;
        await recorder.SendAsync(HttpMethod.Post, $"/Users/{adminId}/Policy", adminPolicy.ToJsonString());

        recorder.Note("-- another user, as a user who is not an administrator");
        var adminUser = JsonNode.Parse(await admin.GetStringAsync($"/Users/{adminId}", token))!.AsObject();
        using (var plain = await LoginAsync("Plain Edge"))
        {
            recorder.SwitchTo(plain, "Plain Edge");
            await recorder.SendAsync(HttpMethod.Post, $"/Users/Password?userId={adminId}", JsonSerializer.Serialize(new { CurrentPw = "x", NewPw = "y" }));
            await recorder.SendAsync(HttpMethod.Post, $"/Users?userId={adminId}", adminUser.ToJsonString());
            await recorder.SendAsync(HttpMethod.Post, $"/Users/Configuration?userId={adminId}", adminUser["Configuration"]!.ToJsonString());
            await recorder.SendAsync(HttpMethod.Post, $"/Users/{adminId}/Configuration", adminUser["Configuration"]!.ToJsonString());
            await recorder.SendAsync(HttpMethod.Post, "/Users/Configuration", user["Configuration"]!.ToJsonString());
            recorder.SwitchTo(admin, "administrator");
        }

        recorder.Note("-- the current user");
        using (var made = await admin.PostAsync(new Uri("/Auth/Keys?app=UserEdges", UriKind.Relative), null, token))
        {
            recorder.Note($"key made: {(int)made.StatusCode}");
        }

        var key = JsonNode.Parse(await admin.GetStringAsync("/Auth/Keys", token))!["Items"]!.AsArray()
            .Single(k => k!["AppName"]!.GetValue<string>() == "UserEdges")!["AccessToken"]!.GetValue<string>();
        using (var keyed = _factory.CreateClient())
        {
            keyed.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", $"MediaBrowser Token=\"{key}\"");
            recorder.SwitchTo(keyed, "API key");
            await recorder.SendAsync(HttpMethod.Get, "/Users/Me");
            recorder.SwitchTo(admin, "administrator");
        }

        using (var gone = await LoginAsync("Gone Edge"))
        {
            await recorder.SendAsync(HttpMethod.Delete, $"/Users/{goneId}");
            using var me = await gone.GetAsync(new Uri("/Users/Me", UriKind.Relative), token);
            recorder.Note($"the current user, after the user was deleted: {(int)me.StatusCode}");
        }

        recorder.Verify(Suite, "flow-user-edges");

        async Task ShowPublicUsersAsync(string when)
        {
            using var anonymous = Anonymous("public-users");
            using var answer = await anonymous.GetAsync(new Uri("/Users/Public", UriKind.Relative), token);
            var names = answer.IsSuccessStatusCode
                ? JsonNode.Parse(await answer.Content.ReadAsStringAsync(token))!.AsArray()
                    .Select(u => u!["Name"]!.GetValue<string>())
                    .Select(n => n == adminName ? "<administrator>" : n)
                    .Order(StringComparer.Ordinal)
                : Enumerable.Empty<string>();
            recorder.Note($"public users, {when}: {(int)answer.StatusCode} [{string.Join(", ", names)}]");
        }
    }

    private static async Task<string> NewUserAsync(HttpRecorder recorder, string name)
    {
        var made = JsonNode.Parse(await recorder.SendAsync(HttpMethod.Post, "/Users/New", JsonSerializer.Serialize(new { Name = name, Password = "edge-secret" })))!;
        return made["Id"]!.GetValue<string>();
    }

    private HttpClient Anonymous(string device)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(AuthHelper.AuthHeaderName, $"MediaBrowser Client=\"Jellyfin Acceptance\", DeviceId=\"user-edges-{device}\", Device=\"{device}\", Version=\"10.8.0\"");
        return client;
    }

    private async Task<HttpClient> LoginAsync(string name)
    {
        var token = TestContext.Current.CancellationToken;
        var header = $"MediaBrowser Client=\"Jellyfin Acceptance\", DeviceId=\"user-edges-{name.Replace(' ', '-')}\", Device=\"{name}\", Version=\"10.8.0\"";
        using var anonymous = _factory.CreateClient();
        anonymous.DefaultRequestHeaders.Add(AuthHelper.AuthHeaderName, header);
        using var content = new StringContent(JsonSerializer.Serialize(new { Username = name, Pw = "edge-secret" }), Encoding.UTF8, "application/json");
        using var login = await anonymous.PostAsync(new Uri("/Users/AuthenticateByName", UriKind.Relative), content, token);
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(AuthHelper.AuthHeaderName, header + $", Token={JsonNode.Parse(await login.Content.ReadAsStringAsync(token))!["AccessToken"]}");
        return client;
    }
}
