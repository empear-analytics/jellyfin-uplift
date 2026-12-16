using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Playlists made from what holds no media: from an empty library alone, from an empty library
/// and then a movie, with nothing said about whether the playlist is public; and an empty library
/// added to a playlist that has a movie. Recorded: the status, the form of the id returned, the
/// media type, whether the playlist is open to everyone, its entries, and whether the time media
/// was last added to it changed.
/// </summary>
/// <remarks>
/// The movie is not real media.
/// </remarks>
public sealed class PlaylistCreateEdgesAcceptanceTests : IClassFixture<PlaylistCreateEdgesAcceptanceTests.PlaylistCreateEdgesFactory>
{
    private const string Suite = "PlaylistCreateEdges";

    private readonly PlaylistCreateEdgesFactory _factory;

    public PlaylistCreateEdgesAcceptanceTests(PlaylistCreateEdgesFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task PlaylistCreateEdges_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "playlistedges-" + Path.GetFileName(_factory.Root));
        OfflineLibraries.Write(root, "films/Edge Film (2004)/Edge Film (2004).mkv");
        Directory.CreateDirectory(Path.Combine(root, "empty"));

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Edge Films", "movies", Path.Combine(root, "films"));
        await OfflineLibraries.AddAsync(_factory, client, "Empty Shelf", "movies", Path.Combine(root, "empty"));
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var libraries = JsonNode.Parse(await client.GetStringAsync("/Library/VirtualFolders", token))!.AsArray().ToDictionary(f => f!["Name"]!.GetValue<string>(), f => f!["ItemId"]!.GetValue<string>());
        var empty = libraries["Empty Shelf"];
        var film = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie&fields=Path", token))!["Items"]!.AsArray()
            .First(m => m!["Path"]!.GetValue<string>().StartsWith(root, StringComparison.Ordinal))!["Id"]!.GetValue<string>();

        var fromEmpty = await CreateAsync("from the empty library", $$"""{"Name":"From Empty","Ids":["{{empty}}"],"UserId":"{{user}}"}""");
        var emptyThenFilm = await CreateAsync("from the empty library and the movie", $$"""{"Name":"Empty Then Film","Ids":["{{empty}}","{{film}}"],"UserId":"{{user}}"}""");
        var withFilm = await CreateAsync("from the movie", $$"""{"Name":"With Film","Ids":["{{film}}"],"UserId":"{{user}}"}""");

        var before = await LastAddedAsync(withFilm);
        await Task.Delay(1100, token);
        using (var added = await client.PostAsync(new Uri($"/Playlists/{withFilm}/Items?ids={empty}&userId={user}", UriKind.Relative), null, token))
        {
            recorder.Note($"the empty library added to With Film: {(int)added.StatusCode}");
        }

        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
        var after = await LastAddedAsync(withFilm);
        recorder.Note($"With Film: last media added {(before is null ? "never" : "set")} before, {(after == before ? "unchanged" : "changed")} after");
        await ShowAsync("With Film", withFilm);
        await ShowAsync("From Empty", fromEmpty);
        await ShowAsync("Empty Then Film", emptyThenFilm);

        recorder.Verify(Suite, "playlist-create-edges");

        async Task<string?> CreateAsync(string title, string body)
        {
            using var response = await client.PostAsync(new Uri("/Playlists", UriKind.Relative), new StringContent(body, Encoding.UTF8, "application/json"), token);
            var text = await response.Content.ReadAsStringAsync(token);
            if (!response.IsSuccessStatusCode)
            {
                recorder.Note($"{title}: {(int)response.StatusCode}");
                return null;
            }

            var id = JsonNode.Parse(text)!["Id"]!.GetValue<string>();
            recorder.Note($"{title}: {(int)response.StatusCode}, id of {id.Length} characters{(id.Contains('-', StringComparison.Ordinal) ? " with dashes" : string.Empty)}");
            return id;
        }

        async Task<string?> LastAddedAsync(string? id)
            => id is null ? null : JsonNode.Parse(await client.GetStringAsync($"/Items/{id}?userId={user}&fields=DateLastMediaAdded", token))!["DateLastMediaAdded"]?.GetValue<string>();

        async Task ShowAsync(string title, string? id)
        {
            if (id is null)
            {
                recorder.Note($"{title}: none");
                return;
            }

            var item = JsonNode.Parse(await client.GetStringAsync($"/Items/{id}?userId={user}", token))!;
            var playlist = JsonNode.Parse(await client.GetStringAsync($"/Playlists/{id}", token))!;
            var entries = JsonNode.Parse(await client.GetStringAsync($"/Playlists/{id}/Items?userId={user}", token))!["Items"]!.AsArray().Select(e => e!["Name"]!.ToString());
            recorder.Note($"{title}: media type {item["MediaType"]}, open to everyone {playlist["OpenAccess"]}, entries [{string.Join(", ", entries)}]");
        }
    }

#pragma warning disable CA1034 // Nested types should not be visible: the fixture belongs to this suite alone.
    /// <summary>
    /// The acceptance server of this suite alone, with an empty library of its own.
    /// </summary>
    public sealed class PlaylistCreateEdgesFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034
}
