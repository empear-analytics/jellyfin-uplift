using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Channels;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Channels;
using MediaBrowser.Model.Entities;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Which channels each user sees: the administrator; a user who blocked one channel; a user who
/// may see only the channels picked for them, with one picked; one with none picked; and one who
/// blocked a channel and has none picked. Recorded: for each user, the channels listed and the
/// answer for each channel asked for by id.
/// </summary>
public sealed class ChannelAccessAcceptanceTests : IClassFixture<ChannelAccessAcceptanceTests.ChannelAccessFactory>
{
    private const string Suite = "ChannelAccess";

    private readonly ChannelAccessFactory _factory;

    public ChannelAccessAcceptanceTests(ChannelAccessFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ChannelAccess_MatchRecording()
    {
        using var admin = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, admin);
        var token = TestContext.Current.CancellationToken;
        var adminId = JsonNode.Parse(await admin.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var channels = JsonNode.Parse(await admin.GetStringAsync($"/Channels?userId={adminId}", token))!["Items"]!.AsArray()
            .ToDictionary(c => c!["Name"]!.GetValue<string>(), c => c!["Id"]!.GetValue<string>());
        var open = channels["Open Channel"];
        var second = channels["Second Channel"];

        recorder.Note("-- the users");
        var users = new List<(string Name, string Id)>
        {
            ("Blocked Viewer", await NewUserAsync(recorder, "Blocked Viewer", p => p["BlockedChannels"] = new JsonArray(open))),
            ("Picked Viewer", await NewUserAsync(recorder, "Picked Viewer", p =>
            {
                p["EnableAllChannels"] = false;
                p["EnabledChannels"] = new JsonArray(second);
            })),
            ("No Channels", await NewUserAsync(recorder, "No Channels", p =>
            {
                p["EnableAllChannels"] = false;
                p["EnabledChannels"] = new JsonArray();
            })),
            ("Blocked And Limited", await NewUserAsync(recorder, "Blocked And Limited", p =>
            {
                p["EnableAllChannels"] = false;
                p["EnabledChannels"] = new JsonArray();
                p["BlockedChannels"] = new JsonArray(open);
            })),
        };

        async Task ShowAsync(HttpClient client, string who, string userId)
        {
            var listed = JsonNode.Parse(await client.GetStringAsync($"/Channels?userId={userId}", token))!["Items"]!.AsArray()
                .Select(c => c!["Name"]!.GetValue<string>())
                .Order(StringComparer.Ordinal);
            recorder.Note($"{who} lists: [{string.Join(", ", listed)}]");
            foreach (var (name, id) in channels.OrderBy(c => c.Key, StringComparer.Ordinal))
            {
                using var answer = await client.GetAsync(new Uri($"/Items/{id}?userId={userId}", UriKind.Relative), token);
                recorder.Note($"  {name}: {(int)answer.StatusCode}");
            }
        }

        await ShowAsync(admin, "the administrator", adminId);
        foreach (var (name, id) in users)
        {
            using var client = await LoginAsync(name);
            await ShowAsync(client, name, id);
        }

        recorder.Verify(Suite, "flow-channel-access");
    }

    private async Task<string> NewUserAsync(HttpRecorder recorder, string name, Action<JsonObject> restrict)
    {
        var token = TestContext.Current.CancellationToken;
        using var admin = await _factory.CreateAuthenticatedClientAsync();
        var id = JsonNode.Parse(await recorder.SendAsync(HttpMethod.Post, "/Users/New", JsonSerializer.Serialize(new { Name = name, Password = "edge-secret" })))!["Id"]!.GetValue<string>();
        var policy = JsonNode.Parse(await admin.GetStringAsync($"/Users/{id}", token))!["Policy"]!.AsObject();
        restrict(policy);
        await recorder.SendAsync(HttpMethod.Post, $"/Users/{id}/Policy", policy.ToJsonString());
        return id;
    }

    private async Task<HttpClient> LoginAsync(string name)
    {
        var token = TestContext.Current.CancellationToken;
        var header = $"MediaBrowser Client=\"Jellyfin Acceptance\", DeviceId=\"channel-access-{name.Replace(' ', '-')}\", Device=\"{name}\", Version=\"10.8.0\"";
        using var anonymous = _factory.CreateClient();
        anonymous.DefaultRequestHeaders.Add(AuthHelper.AuthHeaderName, header);
        using var content = new StringContent(JsonSerializer.Serialize(new { Username = name, Pw = "edge-secret" }), Encoding.UTF8, "application/json");
        using var login = await anonymous.PostAsync(new Uri("/Users/AuthenticateByName", UriKind.Relative), content, token);
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(AuthHelper.AuthHeaderName, header + $", Token={JsonNode.Parse(await login.Content.ReadAsStringAsync(token))!["AccessToken"]}");
        return client;
    }

#pragma warning disable CA1034 // Nested types should not be visible: the fixture belongs to this suite alone.
    /// <summary>
    /// The acceptance server of this suite alone, with two plain channels.
    /// </summary>
    public sealed class ChannelAccessFactory : AcceptanceApplicationFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<IChannel>(new PlainChannel("Open Channel"));
                services.AddSingleton<IChannel>(new PlainChannel("Second Channel"));
            });
        }
    }
#pragma warning restore CA1034

    /// <summary>
    /// A channel open to everyone, with nothing in it.
    /// </summary>
    private sealed class PlainChannel(string name) : IChannel
    {
        public string Name => name;

        public string Description => "A plain channel";

        public string DataVersion => "1";

        public string HomePageUrl => "https://plain.invalid";

        public ChannelParentalRating ParentalRating => ChannelParentalRating.GeneralAudience;

        public InternalChannelFeatures GetChannelFeatures() => new() { MediaTypes = [ChannelMediaType.Video], ContentTypes = [] };

        public bool IsEnabledFor(string userId) => true;

        public Task<ChannelItemResult> GetChannelItems(InternalChannelItemQuery query, CancellationToken cancellationToken)
            => Task.FromResult(new ChannelItemResult { Items = [], TotalRecordCount = 0 });

        public Task<DynamicImageResponse> GetChannelImage(ImageType type, CancellationToken cancellationToken)
            => Task.FromResult(new DynamicImageResponse { HasImage = false });

        public IEnumerable<ImageType> GetSupportedChannelImages() => [];
    }
}
