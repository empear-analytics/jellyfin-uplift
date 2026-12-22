using System;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// The user library routes that still carry the user in the path (Users/{userId}/...), each next to
/// its current form: an item, the root, intros, favourites, ratings, local trailers, special
/// features and the latest items; each route for a user and an item that do not exist; and a
/// person without details read on its own, which is refreshed when it is asked for.
/// </summary>
public sealed class UserLibraryRouteAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "UserLibraryRoutes";

    private const string Unknown = "0badc0de000040008000000000000001";

    private readonly AcceptanceApplicationFactory _factory;

    public UserLibraryRouteAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task UserLibraryRoutes_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        OfflineLibraries.DisableRemoteFetchers(_factory);
        var root = System.IO.Path.Combine(AcceptanceApplicationFactory.MediaFolder, "userlibraryroutes-" + System.IO.Path.GetFileName(_factory.Root));
        OfflineLibraries.Write(root, "Routed (2001)/Routed (2001).mkv");
        OfflineLibraries.Write(root, "Routed (2001)/Routed (2001)-trailer.mkv");
        OfflineLibraries.Write(root, "Routed (2001)/extras/Routed Making Of.mkv");
        OfflineLibraries.Write(root, "Routed (2001)/movie.nfo", "<movie><title>Routed</title><year>2001</year><actor><name>Routed Person</name><role>Lead</role></actor></movie>");
        await OfflineLibraries.AddAsync(_factory, client, "Routed Movies", "movies", root);
        await _factory.ScanLibraryAsync();
        var movie = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie&searchTerm=Routed", token))!["Items"]![0]!["Id"]!.GetValue<string>();

        async Task NoteAsync(string title, HttpMethod method, string url)
        {
            using var request = new HttpRequestMessage(method, url);
            using var response = await client.SendAsync(request, token);
            var text = await response.Content.ReadAsStringAsync(token);
            var summary = string.Empty;
            if (response.IsSuccessStatusCode && text.Length > 0)
            {
                var json = JsonNode.Parse(text)!;
                summary = json switch
                {
                    JsonArray array => $"{array.Count}: {string.Join(", ", array.Select(i => i!["Name"]?.ToString()).Order(StringComparer.Ordinal))}",
                    JsonObject o when o["Items"] is JsonArray items => $"{items.Count} items",
                    JsonObject o when o["Name"] is not null => $"{o["Name"]} ({o["Type"]})",
                    JsonObject o => $"favourite {o["IsFavorite"]}, likes {o["Likes"]?.ToString() ?? "-"}",
                    _ => text,
                };
            }

            recorder.Note($"{title}: {(int)response.StatusCode}{(summary.Length == 0 ? string.Empty : " " + summary)}");
        }

        var forms = new (string Title, HttpMethod Method, string Current, string Legacy)[]
        {
            ("item", HttpMethod.Get, "/Items/{item}?userId={user}", "/Users/{user}/Items/{item}"),
            ("root", HttpMethod.Get, "/Items/Root?userId={user}", "/Users/{user}/Items/Root"),
            ("intros", HttpMethod.Get, "/Items/{item}/Intros?userId={user}", "/Users/{user}/Items/{item}/Intros"),
            ("favourite", HttpMethod.Post, "/UserFavoriteItems/{item}?userId={user}", "/Users/{user}/FavoriteItems/{item}"),
            ("unfavourite", HttpMethod.Delete, "/UserFavoriteItems/{item}?userId={user}", "/Users/{user}/FavoriteItems/{item}"),
            ("like", HttpMethod.Post, "/UserItems/{item}/Rating?userId={user}&likes=true", "/Users/{user}/Items/{item}/Rating?likes=false"),
            ("clear rating", HttpMethod.Delete, "/UserItems/{item}/Rating?userId={user}", "/Users/{user}/Items/{item}/Rating"),
            ("local trailers", HttpMethod.Get, "/Items/{item}/LocalTrailers?userId={user}", "/Users/{user}/Items/{item}/LocalTrailers"),
            ("special features", HttpMethod.Get, "/Items/{item}/SpecialFeatures?userId={user}", "/Users/{user}/Items/{item}/SpecialFeatures"),
            ("latest", HttpMethod.Get, "/Items/Latest?userId={user}", "/Users/{user}/Items/Latest"),
        };

        static string Fill(string url, string user, string item) => url.Replace("{user}", user, StringComparison.Ordinal).Replace("{item}", item, StringComparison.Ordinal);
        foreach (var (title, method, current, legacy) in forms)
        {
            recorder.Note($"-- {title}");
            await NoteAsync("current", method, Fill(current, user, movie));
            await NoteAsync("with the user in the path", method, Fill(legacy, user, movie));
            if (current.Contains("{item}", StringComparison.Ordinal))
            {
                await NoteAsync("current, unknown item", method, Fill(current, user, Unknown));
                await NoteAsync("in the path, unknown item", method, Fill(legacy, user, Unknown));
            }

            await NoteAsync("current, unknown user", method, Fill(current, Unknown, movie));
            await NoteAsync("in the path, unknown user", method, Fill(legacy, Unknown, movie));
        }

        recorder.Note("-- a person without details");
        var person = JsonNode.Parse(await client.GetStringAsync($"/Persons?userId={user}&searchTerm=Routed", token))!["Items"]![0]!["Id"]!.GetValue<string>();
        await NoteAsync("the person, read on its own", HttpMethod.Get, $"/Items/{person}?userId={user}");
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
        await NoteAsync("the person, read again", HttpMethod.Get, $"/Items/{person}?userId={user}");

        recorder.Verify(Suite, "flow-user-library-routes");
    }
}
