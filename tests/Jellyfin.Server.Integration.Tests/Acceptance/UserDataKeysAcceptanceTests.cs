using System;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// What becomes of a user's data for a movie kept under a key the movie no longer has: the
/// administrator and a second user save data for a movie while it has an IMDb id; the id is
/// removed and the administrator saves again; the id comes back. Recorded each time: what each of
/// the two users sees for that movie and for a second movie whose data nobody touched since.
/// </summary>
/// <remarks>
/// A movie's data is stored once per key, and an IMDb id adds a key ahead of the movie's own.
/// The rows under keys the movie no longer reports are kept and take the latest values, so the
/// data is the same whichever key is read first; the rows of other users and other movies stay
/// as they were.
/// </remarks>
public sealed class UserDataKeysAcceptanceTests : IClassFixture<UserDataKeysAcceptanceTests.UserDataKeysFactory>
{
    private const string Suite = "UserDataKeys";

    private readonly UserDataKeysFactory _factory;

    public UserDataKeysAcceptanceTests(UserDataKeysFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task UserDataKeys_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var admin = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = System.IO.Path.Combine(AcceptanceApplicationFactory.MediaFolder, "userdatakeys-" + System.IO.Path.GetFileName(_factory.Root));
        OfflineLibraries.Write(root, "Alpha (2001)/Alpha (2001).mkv");
        OfflineLibraries.Write(root, "Beta (2002)/Beta (2002).mkv");
        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Keyed Movies", "movies", root);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        using (var created = await client.PostAsync(new Uri("/Users/New", UriKind.Relative), new StringContent("{\"Name\":\"Robin\",\"Password\":\"robin-secret\"}", Encoding.UTF8, "application/json"), token))
        {
            recorder.Note($"Robin created: {(int)created.StatusCode}");
        }

        var robin = JsonNode.Parse(await client.GetStringAsync("/Users", token))!.AsArray().First(u => u!["Name"]!.GetValue<string>() == "Robin")!["Id"]!.GetValue<string>();
        var movies = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={admin}&recursive=true&includeItemTypes=Movie&fields=Path", token))!["Items"]!.AsArray()
            .Where(m => m!["Path"]!.GetValue<string>().StartsWith(root, StringComparison.Ordinal))
            .ToList();
        string Movie(string name) => movies.First(m => m!["Name"]!.GetValue<string>().StartsWith(name, StringComparison.Ordinal))!["Id"]!.GetValue<string>();
        var alpha = Movie("Alpha");
        var beta = Movie("Beta");

        await SaveAsync(admin, beta, "{\"IsFavorite\":true,\"PlaybackPositionTicks\":100000000}");
        await SaveAsync(robin, beta, "{\"Played\":true}");
        await SaveAsync(admin, alpha, "{\"PlaybackPositionTicks\":200000000}");
        await ShowAsync("before any id");

        await SetImdbAsync("tt0000001");
        await SaveAsync(admin, alpha, "{\"Likes\":true}");
        await SaveAsync(robin, alpha, "{\"IsFavorite\":true}");
        await ShowAsync("with the IMDb id, after both users saved");

        await SetImdbAsync(null);
        await SaveAsync(admin, alpha, "{\"Rating\":7,\"Played\":true}");
        await ShowAsync("without the id, after the administrator saved");

        await SetImdbAsync("tt0000001");
        await ShowAsync("with the id back");

        recorder.Verify(Suite, "user-data-keys");

        async Task SaveAsync(string userId, string itemId, string body)
        {
            using var response = await client.PostAsync(new Uri($"/UserItems/{itemId}/UserData?userId={userId}", UriKind.Relative), new StringContent(body, Encoding.UTF8, "application/json"), token);
            recorder.Note($"{(userId == admin ? "the administrator" : "Robin")} saves {(itemId == alpha ? "Alpha" : "Beta")} {body}: {(int)response.StatusCode}");
        }

        async Task SetImdbAsync(string? imdb)
        {
            var dto = JsonNode.Parse(await client.GetStringAsync($"/Items/{alpha}?userId={admin}", token))!.AsObject();
            var ids = new JsonObject();
            if (imdb is not null)
            {
                ids["Imdb"] = imdb;
            }

            dto["ProviderIds"] = ids;
            using var response = await client.PostAsync(new Uri($"/Items/{alpha}", UriKind.Relative), new StringContent(dto.ToJsonString(), Encoding.UTF8, "application/json"), token);
            recorder.Note($"-- Alpha's IMDb id set to {imdb ?? "nothing"}: {(int)response.StatusCode}");
        }

        async Task ShowAsync(string title)
        {
            recorder.Note(title + ":");
            foreach (var (who, userId) in new[] { ("the administrator", admin), ("Robin", robin) })
            {
                foreach (var (name, itemId) in new[] { ("Alpha", alpha), ("Beta", beta) })
                {
                    var data = JsonNode.Parse(await client.GetStringAsync($"/UserItems/{itemId}/UserData?userId={userId}", token))!.AsObject();
                    var listed = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={userId}&ids={itemId}&enableImages=false", token))!["Items"]!.AsArray().FirstOrDefault()?["UserData"]?.AsObject();
                    recorder.Note($"  {who}, {name}: {Describe(data)}; listed {Describe(listed)}");
                }
            }
        }

        static string Describe(JsonObject? data)
            => data is null ? "none" : $"played {data["Played"]}, favorite {data["IsFavorite"]}, likes {data["Likes"]?.ToString() ?? "-"}, rating {data["Rating"]?.ToString() ?? "-"}, position {data["PlaybackPositionTicks"]}";
    }

#pragma warning disable CA1034 // Nested types should not be visible: the fixture belongs to this suite alone.
    /// <summary>
    /// The acceptance server of this suite alone, as it adds a user and changes a movie's ids.
    /// </summary>
    public sealed class UserDataKeysFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034
}
