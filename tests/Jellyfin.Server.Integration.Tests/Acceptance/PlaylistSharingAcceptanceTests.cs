using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Jellyfin.Server.Integration.Tests;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Playlists made without a media type, which is taken from what they are made of (a movie, an
/// album, an artist, a genre, a show); two playlists of the same name; replacing a playlist's
/// items; sharing a playlist again and unsharing it; and what becomes of a user's playlists when
/// the user is deleted: shared with an editor, shared with a viewer only, public, and private.
/// </summary>
public sealed class PlaylistSharingAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "PlaylistSharing";

    private readonly AcceptanceApplicationFactory _factory;

    public PlaylistSharingAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task PlaylistSharing_MatchesRecording()
    {
        using var admin = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, admin);
        var token = TestContext.Current.CancellationToken;
        var adminId = JsonNode.Parse(await admin.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        OfflineLibraries.DisableRemoteFetchers(_factory);
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "playlistsharing-" + Path.GetFileName(_factory.Root));

        var movies = Path.Combine(root, "movies");
        foreach (var name in new[] { "List One", "List Two", "List Three" })
        {
            OfflineLibraries.Write(movies, $"{name} (2001)/{name} (2001).mkv");
            OfflineLibraries.Write(movies, $"{name} (2001)/{name} (2001).nfo", $"<movie><title>{name}</title><year>2001</year><genre>Listing</genre><runtime>90</runtime></movie>");
        }

        await OfflineLibraries.AddAsync(_factory, admin, "List Movies", "movies", movies);
        var shows = Path.Combine(root, "shows");
        OfflineLibraries.Write(shows, "List Show/Season 1/List Show S01E01.mkv");
        OfflineLibraries.Write(shows, "List Show/Season 1/List Show S01E02.mkv");
        await OfflineLibraries.AddAsync(_factory, admin, "List Shows", "tvshows", shows);
        var music = Path.Combine(root, "music");
        OfflineLibraries.Write(music, "List Artist/artist.nfo", "<artist><name>List Artist</name></artist>");
        OfflineLibraries.Write(music, "List Artist/List Album/album.nfo", "<album><title>List Album</title><artist>List Artist</artist></album>");
        OfflineLibraries.Write(music, "List Artist/List Album/01 - First Song.flac", "fLaC not really audio");
        OfflineLibraries.Write(music, "List Artist/List Album/02 - Second Song.flac", "fLaC not really audio");
        await OfflineLibraries.AddAsync(_factory, admin, "List Music", "music", music);
        await _factory.ScanLibraryAsync();
        await SeriesNames.SettleAsync(_factory, admin, adminId, shows);

        async Task<string> IdAsync(string path)
            => JsonNode.Parse(await admin.GetStringAsync(path, token))!["Items"]![0]!["Id"]!.GetValue<string>();
        string Items(string types, string name) => $"/Items?userId={adminId}&recursive=true&includeItemTypes={types}&searchTerm={Uri.EscapeDataString(name)}";
        var one = await IdAsync(Items("Movie", "List One"));
        var two = await IdAsync(Items("Movie", "List Two"));
        var three = await IdAsync(Items("Movie", "List Three"));
        var show = await IdAsync(Items("Series", "List Show"));
        var album = await IdAsync(Items("MusicAlbum", "List Album"));
        var artist = await IdAsync(Items("MusicArtist", "List Artist"));
        var genre = await IdAsync($"/Genres?userId={adminId}&searchTerm=Listing");

        async Task<(HttpClient Client, string Id)> UserAsync(string name)
        {
            string id;
            using (var response = await admin.PostAsync(new Uri("/Users/New", UriKind.Relative), new StringContent($$"""{"Name":"{{name}}","Password":"{{name}}-secret"}""", Encoding.UTF8, "application/json"), token))
            {
                id = JsonNode.Parse(await response.Content.ReadAsStringAsync(token))!["Id"]!.GetValue<string>();
            }

            var header = $"MediaBrowser Client=\"Jellyfin Acceptance\", DeviceId=\"lists-{name}\", Device=\"{name}\", Version=\"10.8.0\"";
            using var anonymous = _factory.CreateClient();
            anonymous.DefaultRequestHeaders.Add(AuthHelper.AuthHeaderName, header);
            using var login = await anonymous.PostAsync(new Uri("/Users/AuthenticateByName", UriKind.Relative), new StringContent($$"""{"Username":"{{name}}","Pw":"{{name}}-secret"}""", Encoding.UTF8, "application/json"), token);
            var client = _factory.CreateClient();
            client.DefaultRequestHeaders.Add(AuthHelper.AuthHeaderName, header + $", Token={JsonNode.Parse(await login.Content.ReadAsStringAsync(token))!["AccessToken"]}");
            return (client, id);
        }

        async Task<string?> CreateAsync(HttpClient client, string title, string body)
        {
            using var response = await client.PostAsync(new Uri("/Playlists", UriKind.Relative), new StringContent(body, Encoding.UTF8, "application/json"), token);
            recorder.Note($"{title}: {(int)response.StatusCode}");
            return response.IsSuccessStatusCode ? JsonNode.Parse(await response.Content.ReadAsStringAsync(token))!["Id"]!.GetValue<string>() : null;
        }

        async Task NoteAsync(string title, string id)
        {
            using var response = await admin.GetAsync(new Uri($"/Playlists/{id}", UriKind.Relative), token);
            if (!response.IsSuccessStatusCode)
            {
                recorder.Note($"{title}: {(int)response.StatusCode}");
                return;
            }

            var playlist = JsonNode.Parse(await response.Content.ReadAsStringAsync(token))!;
            var item = JsonNode.Parse(await admin.GetStringAsync($"/Items/{id}?userId={adminId}", token))!;
            var entries = JsonNode.Parse(await admin.GetStringAsync($"/Playlists/{id}/Items?userId={adminId}", token))!["Items"]!.AsArray();
            recorder.Note($"{title}: {item["Name"]}, {item["MediaType"]}, public {playlist["OpenAccess"]}, shares {playlist["Shares"]!.AsArray().Count}, items {string.Join(", ", entries.Select(e => e!["Name"]!.GetValue<string>()))}, runtime {item["RunTimeTicks"]?.ToString() ?? "-"}");
        }

        recorder.Note("-- the media type, from what a playlist is made of");
        foreach (var (what, ids) in new[] { ("a movie", one), ("the album", album), ("the artist", artist), ("the genre", genre), ("the show", show), ("an unknown item", "0badc0de000040008000000000000001") })
        {
            var id = await CreateAsync(admin, $"made of {what}", $$"""{"Name":"Made of {{what}}","Ids":["{{ids}}"],"UserId":"{{adminId}}"}""");
            if (id is not null)
            {
                await NoteAsync($"  made of {what}", id);
            }
        }

        recorder.Note("-- two of the same name, and replacing the items");
        var first = await CreateAsync(admin, "Twice, first", $$"""{"Name":"Twice","Ids":["{{one}}"],"UserId":"{{adminId}}","MediaType":"Video"}""");
        var second = await CreateAsync(admin, "Twice, second", $$"""{"Name":"Twice","Ids":["{{two}}"],"UserId":"{{adminId}}","MediaType":"Video"}""");
        await NoteAsync("  first", first!);
        await NoteAsync("  second", second!);
        recorder.Note("  playlist folders: " + string.Join(", ", JsonNode.Parse(await admin.GetStringAsync($"/Items?userId={adminId}&recursive=true&includeItemTypes=Playlist&searchTerm=Twice&fields=Path", token))!["Items"]!.AsArray().Select(p => Path.GetFileName(p!["Path"]!.GetValue<string>())).Order(StringComparer.Ordinal)));
        using (var response = await admin.PostAsync(new Uri($"/Playlists/{first}", UriKind.Relative), new StringContent($$"""{"Ids":["{{two}}","{{three}}"]}""", Encoding.UTF8, "application/json"), token))
        {
            recorder.Note($"replacing the first one's items: {(int)response.StatusCode}");
        }

        await NoteAsync("  first", first!);

        recorder.Note("-- sharing");
        var (owner, ownerId) = await UserAsync("Lister");
        var (editor, editorId) = await UserAsync("Editor");
        var (viewer, viewerId) = await UserAsync("Viewer");
        var withEditor = await CreateAsync(owner, "Lister's playlist shared with an editor and a viewer", $$"""{"Name":"Shared Both","Ids":["{{one}}"],"MediaType":"Video","IsPublic":false,"Users":[{"UserId":"{{viewerId}}","CanEdit":false},{"UserId":"{{editorId}}","CanEdit":true}]}""");
        var withViewer = await CreateAsync(owner, "Lister's playlist shared with a viewer", $$"""{"Name":"Shared Viewer","Ids":["{{one}}"],"MediaType":"Video","IsPublic":false,"Users":[{"UserId":"{{viewerId}}","CanEdit":false}]}""");
        var open = await CreateAsync(owner, "Lister's public playlist", $$"""{"Name":"Open List","Ids":["{{one}}"],"MediaType":"Video","IsPublic":true}""");
        var closed = await CreateAsync(owner, "Lister's private playlist", $$"""{"Name":"Closed List","Ids":["{{one}}"],"MediaType":"Video","IsPublic":false}""");

        async Task NoteSharesAsync(string title, string id)
        {
            using var response = await owner.GetAsync(new Uri($"/Playlists/{id}/Users", UriKind.Relative), token);
            var shares = response.IsSuccessStatusCode ? JsonNode.Parse(await response.Content.ReadAsStringAsync(token))!.AsArray() : [];
            static string Who(string id, string editor, string viewer) => id == editor ? "Editor" : id == viewer ? "Viewer" : "someone else";
            recorder.Note($"{title}: {(int)response.StatusCode} {string.Join(", ", shares.Select(s => Who(s!["UserId"]!.GetValue<string>().Replace("-", string.Empty, StringComparison.Ordinal), editorId, viewerId) + (s["CanEdit"]!.GetValue<bool>() ? " (edits)" : string.Empty)))}");
        }

        using (var response = await owner.PostAsync(new Uri($"/Playlists/{withViewer}/Users/{viewerId}", UriKind.Relative), new StringContent("""{"CanEdit":true}""", Encoding.UTF8, "application/json"), token))
        {
            recorder.Note($"sharing Shared Viewer with the viewer again, to edit: {(int)response.StatusCode}");
        }

        await NoteSharesAsync("  shares of Shared Viewer", withViewer!);
        using (var response = await owner.DeleteAsync(new Uri($"/Playlists/{withEditor}/Users/{viewerId}", UriKind.Relative), token))
        {
            recorder.Note($"unsharing Shared Both with the viewer: {(int)response.StatusCode}");
        }

        await NoteSharesAsync("  shares of Shared Both", withEditor!);

        await NoteAccessAsync("who may open each playlist while Lister exists");
        recorder.Note("-- Lister is deleted");
        using (var response = await admin.DeleteAsync(new Uri($"/Users/{ownerId}", UriKind.Relative), token))
        {
            recorder.Note($"deleting Lister: {(int)response.StatusCode}");
        }

        await NoteAccessAsync("who may open each playlist after Lister is deleted");

        async Task NoteAccessAsync(string title)
        {
            recorder.Note($"- {title}");
            foreach (var (name, id) in new[] { ("Shared Both", withEditor), ("Shared Viewer", withViewer), ("Open List", open), ("Closed List", closed) })
            {
                var codes = new System.Collections.Generic.List<string>();
                foreach (var (who, client) in new[] { ("administrator", admin), ("Editor", editor), ("Viewer", viewer) })
                {
                    using var response = await client.GetAsync(new Uri($"/Playlists/{id}", UriKind.Relative), token);
                    codes.Add($"{who} {(int)response.StatusCode}");
                }

                recorder.Note($"{name}: {string.Join(", ", codes)}");
            }
        }

        recorder.Verify(Suite, "flow-playlist-sharing");
    }
}
