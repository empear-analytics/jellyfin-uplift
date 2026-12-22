using System;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using SkiaSharp;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Looking after user accounts: the authentication and password reset providers listed; users
/// created with names that are not allowed; a rename that only changes the case and one to a name
/// taken; a policy with an access schedule and each setting of login attempts; a profile picture
/// set, replaced and removed; an unknown user deleted; logins without a user name; and logins of a
/// user whose authentication provider is unknown, and then given in other letter case.
/// Recorded: each request and the parts of the user it changes.
/// </summary>
public sealed class UserAccountsAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "UserAccounts";

    private const string Secret = "account-secret";

    private readonly AcceptanceApplicationFactory _factory;

    public UserAccountsAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task UserAccounts_MatchRecording()
    {
        using var admin = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, admin);
        var token = TestContext.Current.CancellationToken;

        recorder.Note("-- providers");
        await recorder.SendAsync(HttpMethod.Get, "/Auth/Providers");
        await recorder.SendAsync(HttpMethod.Get, "/Auth/PasswordResetProviders");

        recorder.Note("-- names that are not allowed");
        foreach (var name in new[] { string.Empty, "   ", "tab\tname", "new\nline" })
        {
            await recorder.SendAsync(HttpMethod.Post, "/Users/New", JsonSerializer.Serialize(new { Name = name, Password = Secret }));
        }

        recorder.Note("-- renames");
        var holder = await NewUserAsync(recorder, "Account Holder");
        await NewUserAsync(recorder, "Second Account");
        async Task RenameAsync(string id, string name)
        {
            var user = JsonNode.Parse(await admin.GetStringAsync($"/Users/{id}", token))!.AsObject();
            user["Name"] = name;
            await recorder.SendAsync(HttpMethod.Post, $"/Users/{id}", user.ToJsonString());
            recorder.Note("name now: " + JsonNode.Parse(await admin.GetStringAsync($"/Users/{id}", token))!["Name"]);
        }

        await RenameAsync(holder, "account holder");
        await RenameAsync(holder, "Second Account");
        await RenameAsync(holder, "Account Holder");

        recorder.Note("-- policies");
        async Task PolicyAsync(Action<JsonObject> change)
        {
            var policy = JsonNode.Parse(await admin.GetStringAsync($"/Users/{holder}", token))!["Policy"]!.AsObject();
            change(policy);
            await recorder.SendAsync(HttpMethod.Post, $"/Users/{holder}/Policy", policy.ToJsonString());
            var saved = JsonNode.Parse(await admin.GetStringAsync($"/Users/{holder}", token))!["Policy"]!;
            recorder.Note($"saved: schedules {saved["AccessSchedules"]?.ToJsonString()}, login attempts {saved["LoginAttemptsBeforeLockout"]}, all folders {saved["EnableAllFolders"]}, provider {saved["AuthenticationProviderId"]}");
        }

        await PolicyAsync(p =>
        {
            p["AccessSchedules"] = new JsonArray(new JsonObject { ["DayOfWeek"] = "Monday", ["StartHour"] = 8, ["EndHour"] = 17 });
            p["LoginAttemptsBeforeLockout"] = 0;
            p["EnableAllFolders"] = false;
        });
        await PolicyAsync(p =>
        {
            p["AccessSchedules"] = new JsonArray();
            p["LoginAttemptsBeforeLockout"] = -1;
            p["EnableAllFolders"] = true;
        });
        await PolicyAsync(p => p["LoginAttemptsBeforeLockout"] = 5);

        recorder.Note("-- profile picture");
        string Picture(SKColor color)
        {
            using var bitmap = new SKBitmap(8, 8);
            bitmap.Erase(color);
            using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            return Convert.ToBase64String(data.ToArray());
        }

        async Task NotePictureAsync()
        {
            var user = JsonNode.Parse(await admin.GetStringAsync($"/Users/{holder}", token))!;
            recorder.Note($"has a picture: {user["PrimaryImageTag"] is not null}");
        }

        await recorder.SendAsync(HttpMethod.Post, $"/UserImage?userId={holder}", Picture(SKColors.Red), "image/png");
        await NotePictureAsync();
        await recorder.SendAsync(HttpMethod.Post, $"/UserImage?userId={holder}", Picture(SKColors.Blue), "image/png");
        await NotePictureAsync();
        await recorder.SendAsync(HttpMethod.Delete, $"/UserImage?userId={holder}");
        await NotePictureAsync();

        recorder.Note("-- deleting");
        await recorder.SendAsync(HttpMethod.Delete, "/Users/0badc0de00004000800000000000c0de");

        recorder.Note("-- logins (status only)");
        await LoginAsync(recorder, "no user name", string.Empty, Secret);
        await LoginAsync(recorder, "blank user name", "   ", Secret);
        await LoginAsync(recorder, "the holder", "Account Holder", Secret);
        await PolicyAsync(p => p["AuthenticationProviderId"] = "No.Such.AuthenticationProvider");
        await LoginAsync(recorder, "the holder with an unknown provider", "Account Holder", Secret);
        await PolicyAsync(p => p["AuthenticationProviderId"] = "jellyfin.server.implementations.users.defaultauthenticationprovider");
        await LoginAsync(recorder, "the holder with the provider in other letter case", "Account Holder", Secret);
        var after = JsonNode.Parse(await admin.GetStringAsync($"/Users/{holder}", token))!["Policy"]!;
        recorder.Note($"provider after that login: {after["AuthenticationProviderId"]}");

        recorder.Verify(Suite, "flow-user-accounts");
    }

    private static async Task<string> NewUserAsync(HttpRecorder recorder, string name)
        => JsonNode.Parse(await recorder.SendAsync(HttpMethod.Post, "/Users/New", JsonSerializer.Serialize(new { Name = name, Password = Secret })))!["Id"]!.GetValue<string>();

    private async Task LoginAsync(HttpRecorder recorder, string label, string name, string password)
    {
        var token = TestContext.Current.CancellationToken;
        using var anonymous = _factory.CreateClient();
        anonymous.DefaultRequestHeaders.Add(AuthHelper.AuthHeaderName, "MediaBrowser Client=\"Jellyfin Acceptance\", DeviceId=\"user-accounts\", Device=\"Accounts\", Version=\"10.8.0\"");
        using var content = new StringContent(JsonSerializer.Serialize(new { Username = name, Pw = password }), Encoding.UTF8, "application/json");
        using var response = await anonymous.PostAsync(new Uri("/Users/AuthenticateByName", UriKind.Relative), content, token);
        recorder.Note($"login, {label}: {(int)response.StatusCode}");
    }
}
