using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Playlists;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// What media type a new playlist takes from the items it is created with (an artist, an album,
/// a music genre, a genre, a folder of videos or of songs, an artist before a movie, nothing,
/// or a type given by the client), whether it is public, and what the server writes into
/// playlist files of each format when a tagged song with a known run time is added to them.
/// </summary>
/// <remarks>
/// The songs are FLAC files of only their metadata blocks, as in <see cref="TaggedAudioAcceptanceTests"/>,
/// probed by the stand-in for ffprobe of <see cref="ProbedMediaAcceptanceTests"/>.
/// </remarks>
public sealed class PlaylistMediaTypesAcceptanceTests : IClassFixture<PlaylistMediaTypesAcceptanceTests.PlaylistMediaTypesFactory>
{
    private const string Suite = "PlaylistMediaTypes";

    private const string Probe = """
        {
          "streams": [ { "index": 0, "codec_name": "flac", "codec_type": "audio", "sample_rate": "44100", "channels": 2 } ],
          "format": { "format_name": "flac", "duration": "125.0" }
        }
        """;

    private static readonly string[] _formats = ["Saved.wpl", "Saved.zpl", "Saved.m3u", "Saved.m3u8", "Saved.pls"];

    private readonly PlaylistMediaTypesFactory _factory;

    public PlaylistMediaTypesAcceptanceTests(PlaylistMediaTypesFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task PlaylistMediaTypes_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "playlisttypes-" + Path.GetFileName(_factory.Root));
        ProbedMediaAcceptanceTests.UseStandInProbe(_factory, root);

        const string Tagged = "music/Tag Artist/Tag Album/01 - tagged.flac";
        const string Bare = "music/Loose/02 - bare.flac";
        OfflineLibraries.Write(root, Tagged, TaggedAudioAcceptanceTests.Flac([("TITLE", "Tagged Song"), ("ARTIST", "Track Artist"), ("ARTIST", "Second Artist"), ("ALBUMARTIST", "Album Artist"), ("ALBUM", "Tag Album"), ("GENRE", "Jazz")]));
        OfflineLibraries.Write(root, Tagged + ".probe.json", Probe);
        OfflineLibraries.Write(root, Bare, TaggedAudioAcceptanceTests.Flac([]));
        foreach (var name in _formats)
        {
            OfflineLibraries.Write(root, "music/" + name, name.EndsWith(".wpl", StringComparison.Ordinal) || name.EndsWith(".zpl", StringComparison.Ordinal)
                ? "<?wpl version=\"1.0\"?>\n<smil>\n  <head><title>Saved</title></head>\n  <body>\n    <seq>\n      <media src=\"Loose/02 - bare.flac\"/>\n    </seq>\n  </body>\n</smil>\n"
                : name.EndsWith(".pls", StringComparison.Ordinal) ? "[playlist]\nFile1=Loose/02 - bare.flac\nNumberOfEntries=1\nVersion=2\n" : "#EXTM3U\nLoose/02 - bare.flac\n");
        }

        OfflineLibraries.Write(root, "movies/Action Film (2001)/Action Film (2001).mkv");
        OfflineLibraries.Write(root, "movies/Action Film (2001)/movie.nfo", "<movie><title>Action Film</title><genre>Action</genre></movie>");
        OfflineLibraries.Write(root, "mixed/Clips/clip.mkv");
        OfflineLibraries.Write(root, "mixed/Tunes/tune.mp3");
        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Typed Music", "music", Path.Combine(root, "music"));
        await OfflineLibraries.AddAsync(_factory, client, "Typed Movies", "movies", Path.Combine(root, "movies"));
        await OfflineLibraries.AddAsync(_factory, client, "Typed Mixed", null, Path.Combine(root, "mixed"));
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var items = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&fields=Path&enableImages=false", token))!["Items"]!.AsArray()
            .OfType<JsonObject>()
            .Where(i => i["Path"]?.GetValue<string>().StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal) == true)
            .ToList();
        string ByPath(string relative) => items.First(i => i["Path"]!.GetValue<string>() == Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)))["Id"]!.GetValue<string>();
        async Task<string> ByName(string route, string name)
            => JsonNode.Parse(await client.GetStringAsync($"{route}?userId={user}&recursive=true", token))!["Items"]!.AsArray().First(i => i!["Name"]!.GetValue<string>() == name)!["Id"]!.GetValue<string>();
        var artist = await ByName("/Artists/AlbumArtists", "Album Artist");
        var album = items.First(i => i["Type"]!.GetValue<string>() == "MusicAlbum" && i["Name"]!.GetValue<string>() == "Tag Album")["Id"]!.GetValue<string>();
        var musicGenre = await ByName("/MusicGenres", "Jazz");
        var genre = await ByName("/Genres", "Action");
        var movie = ByPath("movies/Action Film (2001)/Action Film (2001).mkv");

        async Task Create(string title, object body)
        {
            recorder.Note($"-- {title}");
            using var response = await client.PostAsync(new Uri("/Playlists", UriKind.Relative), new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"), token);
            recorder.Note($"created: {(int)response.StatusCode}");
            if (!response.IsSuccessStatusCode)
            {
                return;
            }

            var id = JsonNode.Parse(await response.Content.ReadAsStringAsync(token))!["Id"]!.GetValue<string>();

            var playlist = JsonNode.Parse(await client.GetStringAsync($"/Items/{id}?userId={user}", token))!;
            var info = JsonNode.Parse(await client.GetStringAsync($"/Playlists/{id}", token))!;
            var entries = JsonNode.Parse(await client.GetStringAsync($"/Playlists/{id}/Items?userId={user}", token))!["Items"]!.AsArray();
            recorder.Note($"media type {playlist["MediaType"]}, open access {info["OpenAccess"]}, shares {info["Shares"]!.AsArray().Count}, entries [{string.Join(", ", entries.Select(e => e!["Name"]!.ToString()))}]");
        }

        await Create("an album artist", new { Name = "By Artist", Ids = new[] { artist }, UserId = user });
        await Create("an album", new { Name = "By Album", Ids = new[] { album }, UserId = user });
        await Create("a music genre", new { Name = "By Music Genre", Ids = new[] { musicGenre }, UserId = user });
        await Create("a genre", new { Name = "By Genre", Ids = new[] { genre }, UserId = user });
        await Create("a folder of videos", new { Name = "By Clips", Ids = new[] { ByPath("mixed/Clips") }, UserId = user });
        await Create("a folder of songs", new { Name = "By Tunes", Ids = new[] { ByPath("mixed/Tunes") }, UserId = user });
        await Create("an album artist, then a movie", new { Name = "Artist First", Ids = new[] { artist, movie }, UserId = user });
        await Create("a movie, then an album artist", new { Name = "Movie First", Ids = new[] { movie, artist }, UserId = user });
        await Create("nothing", new { Name = "Empty", Ids = Array.Empty<string>(), UserId = user });
        await Create("a movie, the client asks for audio", new { Name = "Asked Audio", Ids = new[] { movie }, UserId = user, MediaType = "Audio" });
        await Create("not public", new { Name = "Private", Ids = Array.Empty<string>(), UserId = user, IsPublic = false });
        await Create("public, shared with its owner", new { Name = "Public", Ids = Array.Empty<string>(), UserId = user, IsPublic = true, Users = new[] { new { UserId = user, CanEdit = true } } });
        await Create("an unknown item", new { Name = "Unknown", Ids = new[] { Guid.NewGuid().ToString("N") }, UserId = user });

        // The tagged song added to a playlist file of each format; a playlist read from a file
        // has no owner, so the administrator is made its owner first.
        var tagged = ByPath(Tagged);
        var libraryManager = _factory.Services.GetRequiredService<ILibraryManager>();
        foreach (var name in _formats)
        {
            var playlist = ByPath("music/" + name);
            var owned = (Playlist)libraryManager.GetItemById(Guid.Parse(playlist))!;
            owned.OwnerUserId = Guid.Parse(user);
            await owned.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, token);
            using var added = await client.PostAsync(new Uri($"/Playlists/{playlist}/Items?ids={tagged}&userId={user}", UriKind.Relative), null, token);
            var text = (await File.ReadAllTextAsync(Path.Combine(root, "music", name), token)).Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\\', '/').TrimEnd();
            recorder.Note($"-- {name} after adding the tagged song: {(int)added.StatusCode}");
            recorder.Note(text);
        }

        recorder.Verify(Suite, "playlist-media-types");
    }

#pragma warning disable CA1034 // Nested types should not be visible: the fixture belongs to this suite alone.
    /// <summary>
    /// The acceptance server of this suite alone, as its media encoder runs the stand-in for ffprobe.
    /// </summary>
    public sealed class PlaylistMediaTypesFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034
}
