using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using SkiaSharp;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Genres, music genres and artists looked up by names with the characters a URL slug replaces
/// (an ampersand, a slash, a question mark) and by names that contain the slug character itself;
/// the genre, music genre and artist lists under a library, under an item that is not a folder,
/// and with studios; and search hints for a show with a status and artwork, its episode, an album
/// and its songs.
/// </summary>
public sealed class GenreSlugAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "GenreSlugs";

    private readonly AcceptanceApplicationFactory _factory;

    public GenreSlugAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task GenreSlugs_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "genreslugs-" + Path.GetFileName(_factory.Root));

        static byte[] Jpeg(int width, int height, SKColor color)
        {
            using var bitmap = new SKBitmap(width, height);
            bitmap.Erase(color);
            using var data = bitmap.Encode(SKEncodedImageFormat.Jpeg, 90);
            return data.ToArray();
        }

        OfflineLibraries.Write(root, "movies/Slug Movie (2001)/Slug Movie (2001).mkv", "not real media");
        OfflineLibraries.Write(root, "movies/Slug Movie (2001)/movie.nfo", "<movie><title>Slug Movie</title><genre>Action &amp; Adventure</genre><genre>War/Politics</genre><genre>Who Knows?</genre><genre>Sci-Fi</genre><studio>Slug Studio</studio></movie>");
        OfflineLibraries.Write(root, "music/Slug Band/Slug Album/01 - Slug Song.mp3", "not real media");
        OfflineLibraries.Write(root, "music/Slug Band/Slug Album/02 - Other Song.mp3", "not real media");
        OfflineLibraries.Write(root, "music/Slug Band/Slug Album/album.nfo", "<album><title>Slug Album</title><artist>Slug Band</artist><albumartist>Slug Band</albumartist><genre>Rock &amp; Roll</genre><genre>Drum-n-Bass</genre><studio>Slug Label</studio></album>");
        OfflineLibraries.Write(root, "shows/Slug Show/Season 1/Slug Show S01E01.mkv", "not real media");
        OfflineLibraries.Write(root, "shows/Slug Show/tvshow.nfo", "<tvshow><title>Slug Show</title><status>Continuing</status></tvshow>");
        OfflineLibraries.Write(root, "shows/Slug Show/landscape.jpg", Jpeg(320, 180, SKColors.SteelBlue));
        OfflineLibraries.Write(root, "shows/Slug Show/fanart.jpg", Jpeg(320, 180, SKColors.IndianRed));
        OfflineLibraries.Write(root, "shows/Slug Show/poster.jpg", Jpeg(200, 300, SKColors.SeaGreen));
        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Slug Movies", "movies", Path.Combine(root, "movies"));
        await OfflineLibraries.AddAsync(_factory, client, "Slug Music", "music", Path.Combine(root, "music"));
        await OfflineLibraries.AddAsync(_factory, client, "Slug Shows", "tvshows", Path.Combine(root, "shows"));
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
        await SeriesNames.SettleAsync(_factory, client, user, root);

        var views = JsonNode.Parse(await client.GetStringAsync("/Library/VirtualFolders", token))!.AsArray();
        string Library(string name) => views.First(v => v!["Name"]!.GetValue<string>() == name)!["ItemId"]!.GetValue<string>();
        async Task<string> ItemAsync(string type, string name)
            => JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes={type}&searchTerm={Uri.EscapeDataString(name)}", token))!["Items"]!.AsArray()
                .First(i => i!["Name"]!.GetValue<string>().StartsWith(name, StringComparison.Ordinal))!["Id"]!.GetValue<string>();

        async Task NameAsync(string path)
        {
            using var response = await client.GetAsync(new Uri(path, UriKind.Relative), token);
            var body = response.IsSuccessStatusCode ? JsonNode.Parse(await response.Content.ReadAsStringAsync(token)) : null;
            recorder.Note($"GET {Uri.UnescapeDataString(path).Replace(user, "<user>", StringComparison.Ordinal)}: {(int)response.StatusCode}{(body is null ? string.Empty : $" {body["Type"]} \"{body["Name"]}\"")}");
        }

        recorder.Note("-- genres by name");
        foreach (var name in new[] { "Action - Adventure", "Action & Adventure", "War-Politics", "Who Knows-", "Sci-Fi", "No Such-Genre" })
        {
            await NameAsync($"/Genres/{Uri.EscapeDataString(name)}?userId={user}");
        }

        foreach (var name in new[] { "Rock - Roll", "Rock & Roll", "Drum-n-Bass", "No Such-Genre", "Nothing" })
        {
            await NameAsync($"/MusicGenres/{Uri.EscapeDataString(name)}?userId={user}");
        }

        await NameAsync($"/Artists/{Uri.EscapeDataString("Slug Band")}?userId={user}");

        var movies = Library("Slug Movies");
        var music = Library("Slug Music");
        var movie = await ItemAsync("Movie", "Slug Movie");
        var album = await ItemAsync("MusicAlbum", "Slug Album");
        movies = movies.Replace("-", string.Empty, StringComparison.Ordinal);
        music = music.Replace("-", string.Empty, StringComparison.Ordinal);
        string Shown(string path) => path.Replace(movies, "<movies>", StringComparison.Ordinal).Replace(music, "<music>", StringComparison.Ordinal).Replace(movie, "<movie>", StringComparison.Ordinal).Replace(album, "<album>", StringComparison.Ordinal);

        recorder.Note("-- lists");
        foreach (var path in new[]
        {
            $"/Genres?userId={user}&parentId={movies}",
            $"/Genres?userId={user}&parentId={music}",
            $"/Genres?userId={user}&parentId={movie}",
            $"/Genres?userId={user}&parentId={movies}&includeItemTypes=Movie",
            $"/MusicGenres?userId={user}&parentId={music}",
            $"/MusicGenres?userId={user}&parentId={album}&includeItemTypes=MusicAlbum",
            $"/Artists?userId={user}&parentId={music}&includeItemTypes=MusicAlbum",
            $"/Artists?userId={user}&parentId={album}",
            $"/Artists?userId={user}&parentId={music}&studios=Slug%20Label",
            $"/Artists?userId={user}&parentId={music}&studios=No%20Such%20Label",
            $"/Artists/AlbumArtists?userId={user}&parentId={music}&includeItemTypes=MusicAlbum",
            $"/Artists/AlbumArtists?userId={user}&parentId={album}",
            $"/Artists/AlbumArtists?userId={user}&parentId={music}&studios=Slug%20Label",
        })
        {
            using var response = await client.GetAsync(new Uri(path, UriKind.Relative), token);
            var shown = Shown(path).Replace(user, "<user>", StringComparison.Ordinal);
            if (!response.IsSuccessStatusCode)
            {
                recorder.Note($"GET {shown}: {(int)response.StatusCode}");
                continue;
            }

            var items = JsonNode.Parse(await response.Content.ReadAsStringAsync(token))!["Items"]!.AsArray();
            var listed = items.Select(i =>
            {
                var counts = new[] { "MovieCount", "SeriesCount", "EpisodeCount", "AlbumCount", "SongCount" }
                    .Where(c => i![c] is not null && i[c]!.GetValue<int>() != 0)
                    .Select(c => $"{c[..^5].ToLowerInvariant()} {i![c]}");
                var text = string.Join(" ", counts);
                return $"{i!["Name"]}{(text.Length == 0 ? string.Empty : $" ({text})")}";
            }).Order(StringComparer.Ordinal);
            recorder.Note($"GET {shown}: {string.Join(", ", listed)}");
        }

        recorder.Note("-- search hints");
        var hints = JsonNode.Parse(await client.GetStringAsync($"/Search/Hints?userId={user}&searchTerm=Slug&limit=20", token))!["SearchHints"]!.AsArray();
        foreach (var hint in hints.OrderBy(h => h!["Type"]!.GetValue<string>(), StringComparer.Ordinal).ThenBy(h => h!["Name"]!.GetValue<string>(), StringComparer.Ordinal))
        {
            var parts = new[] { "IsFolder", "Series", "Status", "AlbumArtist", "Album" }
                .Where(f => hint![f] is not null)
                .Select(f => $"{f} {hint![f]}")
                .Concat(new[] { "Artists" }.Where(f => hint![f] is JsonArray a && a.Count > 0).Select(f => $"{f} {string.Join("+", hint![f]!.AsArray())}"))
                .Concat(new[] { "PrimaryImageTag", "ThumbImageTag", "BackdropImageTag" }.Where(f => hint![f] is not null).Select(f => f.Replace("ImageTag", " image", StringComparison.Ordinal).ToLowerInvariant()));
            recorder.Note($"{hint!["Type"]} {hint["Name"]}: {string.Join(", ", parts)}");
        }

        recorder.Verify(Suite, "flow-genre-slugs");
    }
}
