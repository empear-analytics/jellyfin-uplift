using System;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Emby.Server.Implementations.ScheduledTasks.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Which collections each user sees: a collection whose movies are all rated above a user's limit,
/// one with a movie the user may see, an empty one, one rated above the limit itself, and the same
/// collections for a user who may see only the music library. Recorded: for the administrator and
/// each user, the collections listed and the answer for each collection asked for by id.
/// </summary>
/// <remarks>
/// The first collection adds a library, which starts a scan in the background; the suite waits for
/// it before it creates the other collections, and scans again before the users look.
/// </remarks>
public sealed class BoxSetVisibilityAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "BoxSetVisibility";

    private readonly AcceptanceApplicationFactory _factory;

    public BoxSetVisibilityAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task BoxSetVisibility_MatchRecording()
    {
        var library = await AcceptanceLibrary.GetAsync(_factory);
        using var admin = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, admin);
        var token = TestContext.Current.CancellationToken;
        var adminId = library.UserId.ToString("N");
        string Movie(int index) => library.Movies[index].Id.ToString("N");

        recorder.Note("-- the collections (movies 1 and 2 are rated PG, 3 to 5 are rated R)");
        var names = new[] { "All Restricted", "One Allowed", "Empty Set", "Rated Itself" };
        var members = new[] { $"{Movie(2)},{Movie(3)}", $"{Movie(0)},{Movie(2)}", string.Empty, Movie(1) };
        var ids = new string[names.Length];
        for (var i = 0; i < names.Length; i++)
        {
            var query = members[i].Length == 0 ? string.Empty : "&ids=" + members[i];
            ids[i] = JsonNode.Parse(await recorder.SendAsync(HttpMethod.Post, $"/Collections?name={Uri.EscapeDataString(names[i])}{query}"))!["Id"]!.GetValue<string>();

            // The first collection adds the collections library and starts a scan in the background.
            // A scan that overlaps a later collection can save it without its members, so let it end.
            if (i == 0)
            {
                await _factory.RunTaskAsync<RefreshMediaLibraryTask>();
            }
        }

        await _factory.RunTaskAsync<RefreshMediaLibraryTask>();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        // Under load the scan may not have linked the movies to their collections yet: wait until
        // the administrator sees every member, for at most thirty seconds, and say what was seen if not.
        var expected = members.Select(m => m.Length == 0 ? 0 : m.Split(',').Length).ToArray();
        var seen = new int[names.Length];
        for (var attempt = 0; attempt < 300 && !seen.SequenceEqual(expected); attempt++)
        {
            if (attempt > 0)
            {
                await Task.Delay(100, token);
            }

            for (var i = 0; i < names.Length; i++)
            {
                seen[i] = JsonNode.Parse(await admin.GetStringAsync($"/Items?userId={adminId}&parentId={ids[i]}&enableImages=false", token))!["Items"]!.AsArray().Count;
            }
        }

        Assert.True(seen.SequenceEqual(expected), $"Collection members after 30 s: seen [{string.Join(", ", seen)}], expected [{string.Join(", ", expected)}].");

        var rated = JsonNode.Parse(await admin.GetStringAsync($"/Items/{ids[3]}?userId={adminId}", token))!.AsObject();
        rated["OfficialRating"] = "R";
        await recorder.SendAsync(HttpMethod.Post, $"/Items/{ids[3]}", rated.ToJsonString());

        recorder.Note("-- the users");
        var kidId = await NewUserAsync(recorder, "Rated Kid", p => p["MaxParentalRating"] = 10);
        var musicId = await NewUserAsync(recorder, "Music Listener", p =>
        {
            p["EnableAllFolders"] = false;
            p["EnabledFolders"] = new JsonArray(library.Folders["music"].Id.ToString("N"));
        });

        async Task ShowAsync(HttpClient client, string who, string userId)
        {
            var listed = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={userId}&recursive=true&includeItemTypes=BoxSet&enableImages=false", token))!["Items"]!.AsArray()
                .Select(b => b!["Name"]!.GetValue<string>())
                .Where(n => names.Contains(n))
                .Order(StringComparer.Ordinal);
            recorder.Note($"{who} lists: [{string.Join(", ", listed)}]");
            for (var i = 0; i < names.Length; i++)
            {
                using var answer = await client.GetAsync(new Uri($"/Items/{ids[i]}?userId={userId}", UriKind.Relative), token);
                var children = answer.IsSuccessStatusCode
                    ? JsonNode.Parse(await client.GetStringAsync($"/Items?userId={userId}&parentId={ids[i]}&enableImages=false", token))!["Items"]!.AsArray().Count.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    : "-";
                recorder.Note($"  {names[i]}: {(int)answer.StatusCode}, {children} movies shown");
            }
        }

        await ShowAsync(admin, "the administrator", adminId);
        using (var kid = await LoginAsync("Rated Kid"))
        {
            await ShowAsync(kid, "Rated Kid", kidId);
        }

        using (var listener = await LoginAsync("Music Listener"))
        {
            await ShowAsync(listener, "Music Listener", musicId);
        }

        recorder.Verify(Suite, "flow-boxset-visibility");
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
        var header = $"MediaBrowser Client=\"Jellyfin Acceptance\", DeviceId=\"boxset-visibility-{name.Replace(' ', '-')}\", Device=\"{name}\", Version=\"10.8.0\"";
        using var anonymous = _factory.CreateClient();
        anonymous.DefaultRequestHeaders.Add(AuthHelper.AuthHeaderName, header);
        using var content = new StringContent(JsonSerializer.Serialize(new { Username = name, Pw = "edge-secret" }), Encoding.UTF8, "application/json");
        using var login = await anonymous.PostAsync(new Uri("/Users/AuthenticateByName", UriKind.Relative), content, token);
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(AuthHelper.AuthHeaderName, header + $", Token={JsonNode.Parse(await login.Content.ReadAsStringAsync(token))!["AccessToken"]}");
        return client;
    }
}
