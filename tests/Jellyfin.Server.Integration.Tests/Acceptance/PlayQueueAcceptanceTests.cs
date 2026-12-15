using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Session;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// What the administrator's play commands send to Lee's session: an episode of a scanned show,
/// with next-episode autoplay on and off; two episodes; a movie; eight movies shuffled; and the
/// same commands once Lee may no longer play media. Recorded: each command's status, and the
/// items, by name, of the play message the session received.
/// </summary>
/// <remarks>
/// A class of its own, with a show and movies of its own. Lee's session is made controllable by a
/// controller made in process, which keeps the play messages. Shuffled items are recorded as
/// whether they are the same items and whether their order changed (eight items keep their order
/// once in 40,320 shuffles).
/// </remarks>
public sealed class PlayQueueAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "PlayQueue";

    private const string Client = "Play Queue Client";

    private readonly AcceptanceApplicationFactory _factory;

    public PlayQueueAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task PlayQueue_MatchRecording()
    {
        using var admin = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, admin);
        var token = TestContext.Current.CancellationToken;
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "play-queue-" + Path.GetFileName(_factory.Root));

        for (var i = 1; i <= 4; i++)
        {
            OfflineLibraries.Write(root, $"shows/Queue Show/Season 1/Queue Show S01E0{i}.mkv");
        }

        for (var i = 1; i <= 8; i++)
        {
            OfflineLibraries.Write(root, $"movies/Queue Movie {i} (200{i})/Queue Movie {i} (200{i}).mkv");
        }

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, admin, "Queue Shows", "tvshows", Path.Combine(root, "shows"));
        await OfflineLibraries.AddAsync(_factory, admin, "Queue Movies", "movies", Path.Combine(root, "movies"));
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var adminId = JsonNode.Parse(await admin.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var found = JsonNode.Parse(await admin.GetStringAsync($"/Items?userId={adminId}&recursive=true&includeItemTypes=Episode,Movie&fields=Path", token))!["Items"]!.AsArray()
            .OfType<JsonObject>()
            .Where(i => i["Path"]!.GetValue<string>().StartsWith(root, StringComparison.Ordinal))
            .ToList();
        var episodes = found.Where(i => i["Type"]!.GetValue<string>() == "Episode").OrderBy(i => i["IndexNumber"]?.GetValue<int>() ?? 0).Select(i => Guid.Parse(i["Id"]!.GetValue<string>())).ToArray();
        var movies = found.Where(i => i["Type"]!.GetValue<string>() == "Movie").OrderBy(i => i["Name"]!.GetValue<string>(), StringComparer.Ordinal).Select(i => Guid.Parse(i["Id"]!.GetValue<string>())).ToArray();
        var names = found.ToDictionary(
            i => Guid.Parse(i["Id"]!.GetValue<string>()),
            i => i["Type"]!.GetValue<string>() == "Episode" ? $"E{i["IndexNumber"]?.GetValue<int>()}" : i["Name"]!.GetValue<string>());
        recorder.Note($"episodes found: {episodes.Length}, movies found: {movies.Length}");

        var (lee, leeId) = await SignInAsync(admin, "Lee", "queue-lee");
        using var leeHttp = lee;
        using (await lee.PostAsync(new Uri("/Sessions/Capabilities?playableMediaTypes=Video&supportsMediaControl=true", UriKind.Relative), null, token))
        {
        }

        var session = _factory.Services.GetRequiredService<ISessionManager>().Sessions.First(s => s.DeviceId == "queue-lee");
        var controller = new PlayCapture();
        session.AddController(controller);

        async Task PlayAsync(string label, string command, params Guid[] ids)
        {
            controller.Received.Clear();
            using var response = await admin.PostAsync(new Uri($"/Sessions/{session.Id}/Playing?playCommand={command}&itemIds={string.Join(",", ids.Select(i => i.ToString("N")))}", UriKind.Relative), null, token);
            var sent = controller.Received.LastOrDefault();
            string shown;
            if (sent is null)
            {
                shown = "nothing sent";
            }
            else if (command == "PlayShuffle")
            {
                shown = $"{sent.PlayCommand}, the same items {sent.ItemIds.Order().SequenceEqual(ids.Order())}, in the given order {sent.ItemIds.SequenceEqual(ids)}";
            }
            else
            {
                shown = $"{sent.PlayCommand} [{string.Join(", ", sent.ItemIds.Select(i => names.TryGetValue(i, out var n) ? n : "an unknown item"))}]";
            }

            var body = response.IsSuccessStatusCode ? string.Empty : $" {await response.Content.ReadAsStringAsync(token)}";
            recorder.Note($"{label}: {(int)response.StatusCode}{body}; {shown}");
        }

        async Task AllAsync()
        {
            await PlayAsync("episode 2", "PlayNow", episodes[1]);
            await PlayAsync("episode 4", "PlayNow", episodes[3]);
            await PlayAsync("episodes 1 and 3", "PlayNow", episodes[0], episodes[2]);
            await PlayAsync("movie 1", "PlayNow", movies[0]);
            await PlayAsync("eight movies shuffled", "PlayShuffle", movies);
        }

        recorder.Note("-- next-episode autoplay on");
        await AllAsync();

        await ChangeAsync(admin, leeId, "Configuration", c => c["EnableNextEpisodeAutoPlay"] = false);
        recorder.Note("-- next-episode autoplay off");
        await PlayAsync("episode 2", "PlayNow", episodes[1]);

        await ChangeAsync(admin, leeId, "Policy", p => p["EnableMediaPlayback"] = false);
        recorder.Note("-- Lee may not play media");
        await PlayAsync("episode 2", "PlayNow", episodes[1]);
        await PlayAsync("movie 1", "PlayNow", movies[0]);

        recorder.Verify(Suite, "flow-play-queue");
    }

    private static async Task ChangeAsync(HttpClient admin, string userId, string part, Action<JsonObject> change)
    {
        var token = TestContext.Current.CancellationToken;
        var value = JsonNode.Parse(await admin.GetStringAsync($"/Users/{userId}", token))![part]!.AsObject();
        change(value);
        using var response = await admin.PostAsync(new Uri($"/Users/{userId}/{part}", UriKind.Relative), new StringContent(value.ToJsonString(), Encoding.UTF8, "application/json"), token);
        response.EnsureSuccessStatusCode();
    }

    private async Task<(HttpClient Client, string UserId)> SignInAsync(HttpClient admin, string name, string deviceId)
    {
        var token = TestContext.Current.CancellationToken;
        using var created = await admin.PostAsync(new Uri("/Users/New", UriKind.Relative), new StringContent(JsonSerializer.Serialize(new { Name = name, Password = name + "-secret" }), Encoding.UTF8, "application/json"), token);
        var userId = JsonNode.Parse(await created.Content.ReadAsStringAsync(token))!["Id"]!.GetValue<string>();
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
    /// A controller that takes media control and keeps the play messages it is sent.
    /// </summary>
    private sealed class PlayCapture : ISessionController
    {
        public List<PlayRequest> Received { get; } = [];

        public bool IsSessionActive => true;

        public bool SupportsMediaControl => true;

        public Task SendMessage<T>(SessionMessageType name, Guid messageId, T data, CancellationToken cancellationToken)
        {
            if (data is PlayRequest play)
            {
                Received.Add(new PlayRequest { ItemIds = [.. play.ItemIds], PlayCommand = play.PlayCommand });
            }

            return Task.CompletedTask;
        }
    }
}
