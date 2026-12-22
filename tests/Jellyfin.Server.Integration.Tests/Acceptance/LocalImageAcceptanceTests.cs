using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Acceptance tests for images kept next to the media: a scan finds posters, fan art, banners,
/// logos, disc art, season posters, episode thumbnails, album covers and extra fan art by their
/// names; a refresh notices a removed image; and an uploaded image is saved next to the media.
/// </summary>
/// <remarks>
/// A class of its own, with libraries of its own that save images next to the media, and no
/// remote fetcher. The media files are not real media; the images are a one-pixel PNG. Set
/// JELLYFIN_ACCEPTANCE_RECORD=1 to (re)record.
/// </remarks>
[TestCaseOrderer(typeof(OrdinalTestCaseOrderer))]
public sealed class LocalImageAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "LocalImages";

    // The lists leave images out: the order of an item's backdrop tags in a list follows the
    // database, and may differ from the order of the item's backdrops, which /Images lists.
    private const string Fields = "fields=Path&enableImages=false";

    private static readonly byte[] _png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    private static readonly SemaphoreSlim _lock = new(1, 1);
    private static readonly System.Collections.Generic.Dictionary<AcceptanceApplicationFactory, string> _roots = [];

    private static readonly string[] _media =
    [
        "movies/Posters (2001)/Posters (2001).mkv",
        "movies/Named (2002)/Named (2002).mkv",
        "movies/Loose (2003).mkv",
        "movies/Bare (2004)/Bare (2004).mkv",
        "shows/Show I/Season 01/Show I S01E01.mkv",
        "shows/Show I/Season 01/Show I S01E02.mkv",
        "shows/Show I/Specials/Show I S00E01.mkv",
        "music/Band I/Album I/01 - Track.mp3"
    ];

    private static readonly string[] _images =
    [
        "movies/Posters (2001)/poster.png",
        "movies/Posters (2001)/fanart.png",
        "movies/Posters (2001)/backdrop2.png",
        "movies/Posters (2001)/banner.png",
        "movies/Posters (2001)/logo.png",
        "movies/Posters (2001)/clearart.png",
        "movies/Posters (2001)/disc.png",
        "movies/Posters (2001)/landscape.png",
        "movies/Posters (2001)/extrafanart/one.png",
        "movies/Posters (2001)/extrafanart/two.png",
        "movies/Named (2002)/Named (2002)-poster.png",
        "movies/Named (2002)/Named (2002)-fanart.png",
        "movies/Named (2002)/folder.png",
        "movies/Loose (2003)-poster.png",
        "movies/Loose (2003).png",
        "shows/Show I/poster.png",
        "shows/Show I/fanart.png",
        "shows/Show I/banner.png",
        "shows/Show I/season01-poster.png",
        "shows/Show I/season01-banner.png",
        "shows/Show I/season-specials-poster.png",
        "shows/Show I/Season 01/folder.png",
        "shows/Show I/Season 01/Show I S01E01-thumb.png",
        "shows/Show I/Season 01/metadata/Show I S01E02.png",
        "music/Band I/folder.png",
        "music/Band I/backdrop.png",
        "music/Band I/Album I/cover.png",
        "music/Band I/Album I/disc.png"
    ];

    private readonly AcceptanceApplicationFactory _factory;

    public LocalImageAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task FoundImages_MatchRecording()
    {
        var root = await EnsureLibrariesAsync();
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client) { MaskEtags = true };
        var user = await UserIdAsync(client);
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        foreach (var type in new[] { "Movie", "Series", "Season", "Episode", "MusicArtist", "MusicAlbum" })
        {
            // The items are listed by path alone: on Windows a scan racing another suite's server
            // sometimes names the series after the media root rather than its own folder, and that
            // name is no business of this suite's. Their images are recorded in full.
            var items = Items(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes={type}&{Fields}", TestContext.Current.CancellationToken))
                .OrderBy(i => i["Path"]?.ToString(), StringComparer.Ordinal)
                .ToArray();
            recorder.Note($"-- {type}: {items.Length}");
            foreach (var item in items)
            {
                recorder.Note(Path.GetRelativePath(root, item["Path"]!.ToString()).Replace('\\', '/'));
                await recorder.SendAsync(HttpMethod.Get, $"/Items/{item["Id"]}/Images");
            }
        }

        recorder.Verify(Suite, "flow-scanned-images");
    }

    [Fact]
    public async Task SavedAndRemovedImages_MatchRecording()
    {
        var root = await EnsureLibrariesAsync();
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client) { MaskEtags = true };
        var user = await UserIdAsync(client);
        async Task<string> Find(string type, string name)
        {
            var items = Items(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes={type}&searchTerm={Uri.EscapeDataString(name)}", TestContext.Current.CancellationToken));
            return items.First(i => i["Name"]!.ToString() == name)["Id"]!.ToString();
        }

        void NoteFolder(string relative)
        {
            var folder = Path.Combine([root, .. relative.Split('/')]);
            var files = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(folder, f).Replace('\\', '/'))
                .Order(StringComparer.Ordinal);
            recorder.Note($"-- files in {relative}: {string.Join(", ", files)}");
        }

        recorder.Note("-- images uploaded to a movie are saved next to it");
        var bare = await Find("Movie", "Bare (2004)");
        foreach (var type in new[] { "Primary", "Backdrop", "Backdrop", "Banner", "Logo", "Thumb", "Art", "Disc" })
        {
            await recorder.SendAsync(HttpMethod.Post, $"/Items/{bare}/Images/{type}", Convert.ToBase64String(_png), "image/png");
        }

        NoteFolder("movies/Bare (2004)");
        await recorder.SendAsync(HttpMethod.Get, $"/Items/{bare}/Images");
        await recorder.SendAsync(HttpMethod.Delete, $"/Items/{bare}/Images/Backdrop/0");
        await recorder.SendAsync(HttpMethod.Delete, $"/Items/{bare}/Images/Logo");
        NoteFolder("movies/Bare (2004)");

        recorder.Note("-- and to a season, an episode, an album and a movie in a mixed folder");
        foreach (var (type, name) in new[] { ("Season", "Season 1"), ("Episode", "Show I S01E02"), ("MusicAlbum", "Album I"), ("Movie", "Loose") })
        {
            var id = await Find(type, name);
            await recorder.SendAsync(HttpMethod.Post, $"/Items/{id}/Images/Primary", Convert.ToBase64String(_png), "image/png");
            await recorder.SendAsync(HttpMethod.Post, $"/Items/{id}/Images/Backdrop", Convert.ToBase64String(_png), "image/png");
        }

        NoteFolder("shows/Show I");
        NoteFolder("music/Band I");
        recorder.Note("-- files in movies, at the top: " + string.Join(", ", Directory.EnumerateFiles(Path.Combine(root, "movies")).Select(Path.GetFileName).Order(StringComparer.Ordinal)));

        recorder.Note("-- a removed image is gone after a refresh");
        var posters = await Find("Movie", "Posters (2001)");
        File.Delete(Path.Combine(root, "movies", "Posters (2001)", "banner.png"));
        File.Delete(Path.Combine(root, "movies", "Posters (2001)", "extrafanart", "two.png"));
        await _factory.WhileRefreshingAsync(() => recorder.SendAsync(HttpMethod.Post, $"/Items/{posters}/Refresh?metadataRefreshMode=Default&imageRefreshMode=Default"));
        await recorder.SendAsync(HttpMethod.Get, $"/Items/{posters}/Images");
        await _factory.WhileRefreshingAsync(() => recorder.SendAsync(HttpMethod.Post, $"/Items/{posters}/Refresh?metadataRefreshMode=FullRefresh&imageRefreshMode=FullRefresh&replaceAllImages=true"));
        await recorder.SendAsync(HttpMethod.Get, $"/Items/{posters}/Images");

        recorder.Verify(Suite, "flow-saved-and-removed-images");
    }

    private static JsonObject[] Items(string body)
        => [.. (JsonNode.Parse(body)?["Items"] as JsonArray ?? []).OfType<JsonObject>()];

    private static async Task<string> UserIdAsync(HttpClient client)
        => JsonNode.Parse(await client.GetStringAsync("/Users/Me", TestContext.Current.CancellationToken))!["Id"]!.GetValue<string>();

    private async Task<string> EnsureLibrariesAsync()
    {
        await _lock.WaitAsync(TestContext.Current.CancellationToken);
        try
        {
            if (!_roots.TryGetValue(_factory, out var root))
            {
                root = await CreateLibrariesAsync();
                _roots[_factory] = root;
            }

            return root;
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task<string> CreateLibrariesAsync()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "images-" + Path.GetFileName(_factory.Root));
        foreach (var file in _media)
        {
            OfflineLibraries.Write(root, file);
        }

        foreach (var file in _images)
        {
            OfflineLibraries.Write(root, file, _png);
        }

        OfflineLibraries.DisableRemoteFetchers(_factory);
        foreach (var (name, type, folder) in new[] { ("Image Movies", "movies", "movies"), ("Image Shows", "tvshows", "shows"), ("Image Music", "music", "music") })
        {
            await OfflineLibraries.AddAsync(_factory, client, name, type, Path.Combine(root, folder), saveLocalMetadata: true);
        }

        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
        return root;
    }
}
