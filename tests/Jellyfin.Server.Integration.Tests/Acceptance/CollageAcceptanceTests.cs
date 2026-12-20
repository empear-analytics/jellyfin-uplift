using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using SkiaSharp;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Acceptance tests for the images the server composes from other items' images: a movie
/// library's wide cover with its name drawn on it, a playlist's square collage, a genre's, a
/// photo album's, a music library whose artist has images, and a library and a playlist whose
/// items have no images.
/// </summary>
/// <remarks>
/// The media have real JPEG posters and backdrops, so the collages are drawn. Only the status,
/// type and size of each composed image are recorded, not its bytes (they may differ between
/// Skia builds and fonts). A class of its own, with libraries of its own. Set
/// JELLYFIN_ACCEPTANCE_RECORD=1 to (re)record.
/// </remarks>
public sealed class CollageAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "Collages";

    private const string Dynamic = "Dynamic Image Provider";

    private readonly AcceptanceApplicationFactory _factory;

    public CollageAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Collages_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "collages-" + Path.GetFileName(_factory.Root));

        static byte[] Jpeg(int width, int height, SKColor color)
        {
            using var bitmap = new SKBitmap(width, height);
            bitmap.Erase(color);
            using var data = bitmap.Encode(SKEncodedImageFormat.Jpeg, 90);
            return data.ToArray();
        }

        var colors = new[] { SKColors.SteelBlue, SKColors.IndianRed, SKColors.SeaGreen, SKColors.Goldenrod, SKColors.SlateGray };
        for (var i = 0; i < 5; i++)
        {
            var folder = $"movies/Collage Movie {i + 1} (200{i})";
            OfflineLibraries.Write(root, $"{folder}/Collage Movie {i + 1} (200{i}).mkv", "not real media");
            OfflineLibraries.Write(root, $"{folder}/poster.jpg", Jpeg(200, 300, colors[i]));
            OfflineLibraries.Write(root, $"{folder}/fanart.jpg", Jpeg(320, 180, colors[i]));
            OfflineLibraries.Write(root, $"{folder}/movie.nfo", $"<movie><title>Collage Movie {i + 1}</title><genre>{(i < 4 ? "Collage Drama" : "Collage Comedy")}</genre></movie>");
        }

        OfflineLibraries.Write(root, "plain/Plain Movie (2010)/Plain Movie (2010).mkv", "not real media");
        for (var i = 0; i < 4; i++)
        {
            var album = $"music/Collage Artist/Collage Album {i + 1}";
            OfflineLibraries.Write(root, $"{album}/01 - Song {i + 1}.mp3", "not real media");
            OfflineLibraries.Write(root, $"{album}/folder.jpg", Jpeg(300, 300, colors[i]));
        }

        OfflineLibraries.Write(root, "music/Collage Artist/folder.jpg", Jpeg(300, 300, SKColors.DarkOrchid));
        OfflineLibraries.Write(root, "music/Collage Artist/backdrop.jpg", Jpeg(320, 180, SKColors.DarkOrchid));
        for (var i = 0; i < 3; i++)
        {
            OfflineLibraries.Write(root, $"photos/Collage Album/photo{i + 1}.jpg", Jpeg(400, 300, colors[i]));
        }

        OfflineLibraries.DisableRemoteFetchers(_factory, Dynamic);
        await OfflineLibraries.AddAsync(_factory, client, "Collage Movies", "movies", Path.Combine(root, "movies"), imageFetchers: [Dynamic]);
        await OfflineLibraries.AddAsync(_factory, client, "Collage Plain", "movies", Path.Combine(root, "plain"), imageFetchers: [Dynamic]);
        await OfflineLibraries.AddAsync(_factory, client, "Collage Music", "music", Path.Combine(root, "music"), imageFetchers: [Dynamic]);
        await OfflineLibraries.AddAsync(_factory, client, "Collage Photos", "homevideos", Path.Combine(root, "photos"), imageFetchers: [Dynamic]);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        async Task<JsonArray> ItemsAsync(string query)
            => JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true{query}", token))!["Items"]!.AsArray();

        var movies = (await ItemsAsync("&includeItemTypes=Movie&fields=Path")).Where(m => m!["Path"]!.GetValue<string>().StartsWith(root, StringComparison.Ordinal)).ToList();
        string Movie(string name) => movies.First(m => m!["Name"]!.GetValue<string>() == name)!["Id"]!.GetValue<string>();
        recorder.Note("movies: " + string.Join(", ", movies.Select(m => $"{m!["Name"]} [{string.Join("+", (m["ImageTags"] as JsonObject ?? []).Select(t => t.Key))}]").Order(StringComparer.Ordinal)));

        // Playlists: one of movies with posters, one of a movie without images.
        async Task<string> PlaylistAsync(string name, params string[] ids)
        {
            using var response = await client.PostAsync(new Uri("/Playlists", UriKind.Relative), new StringContent($$"""{"Name":"{{name}}","Ids":[{{string.Join(",", ids.Select(i => $"\"{i}\""))}}],"UserId":"{{user}}","MediaType":"Video"}""", Encoding.UTF8, "application/json"), token);
            return JsonNode.Parse(await response.Content.ReadAsStringAsync(token))!["Id"]!.GetValue<string>();
        }

        var playlist = await PlaylistAsync("Collage Playlist", Movie("Collage Movie 1"), Movie("Collage Movie 2"), Movie("Collage Movie 3"), Movie("Collage Movie 4"));
        var plain = movies.FirstOrDefault(m => m!["Name"]!.GetValue<string>().StartsWith("Plain Movie", StringComparison.Ordinal))?["Id"]?.GetValue<string>();
        var bare = plain is null ? null : await PlaylistAsync("Bare Playlist", plain);

        var views = JsonNode.Parse(await client.GetStringAsync($"/Library/VirtualFolders", token))!.AsArray();
        string Library(string name) => views.First(v => v!["Name"]!.GetValue<string>() == name)!["ItemId"]!.GetValue<string>();
        var genre = JsonNode.Parse(await client.GetStringAsync("/Genres/Collage%20Drama", token))!["Id"]!.GetValue<string>();
        var photoAlbum = (await ItemsAsync("&includeItemTypes=PhotoAlbum")).FirstOrDefault()?["Id"]?.GetValue<string>();

        var targets = new (string Name, string? Id)[]
        {
            ("the movie library", Library("Collage Movies")),
            ("the library without images", Library("Collage Plain")),
            ("the music library", Library("Collage Music")),
            ("the playlist", playlist),
            ("the playlist without images", bare),
            ("the genre", genre),
            ("the photo album", photoAlbum),
        };

        await _factory.WhileRefreshingAsync(async () =>
        {
            foreach (var (_, id) in targets)
            {
                if (id is not null)
                {
                    using (await client.PostAsync(new Uri($"/Items/{id}/Refresh?metadataRefreshMode=Default&imageRefreshMode=FullRefresh&replaceAllImages=true", UriKind.Relative), null, token))
                    {
                    }
                }
            }
        });

        foreach (var (name, id) in targets)
        {
            if (id is null)
            {
                recorder.Note($"{name}: not found");
                continue;
            }

            using var response = await client.GetAsync(new Uri($"/Items/{id}/Images/Primary", UriKind.Relative), token);
            if (!response.IsSuccessStatusCode)
            {
                recorder.Note($"{name}: {(int)response.StatusCode} {response.StatusCode}");
                continue;
            }

            var bytes = await response.Content.ReadAsByteArrayAsync(token);
            using var image = SKBitmap.Decode(bytes);
            recorder.Note($"{name}: {(int)response.StatusCode} {response.Content.Headers.ContentType}, {image?.Width}x{image?.Height}");
        }

        recorder.Verify(Suite, "flow-collages");
    }
}
