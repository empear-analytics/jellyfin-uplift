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
/// Which items lend their posters when the server composes an image for a playlist or a view:
/// a playlist of episodes whose series has a poster, one of episodes whose series has none, one
/// of songs whose album has a cover; the grouped movie and TV views of a user, the folder view,
/// and the playlists view. Recorded: whether each gets an image, and its size.
/// </summary>
/// <remarks>
/// The media are not real; the posters and the cover are real JPEG files, so the images are drawn.
/// Only the status and size of each composed image are recorded, not its bytes.
/// </remarks>
public sealed class CollageSourcesAcceptanceTests : IClassFixture<CollageSourcesAcceptanceTests.CollageSourcesFactory>
{
    private const string Suite = "CollageSources";

    private const string Dynamic = "Dynamic Image Provider";

    private readonly CollageSourcesFactory _factory;

    public CollageSourcesAcceptanceTests(CollageSourcesFactory factory)
    {
        _factory = factory;
    }

    private static byte[] Jpeg(int width, int height, SKColor color)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(color);
        using var data = bitmap.Encode(SKEncodedImageFormat.Jpeg, 90);
        return data.ToArray();
    }

    [Fact]
    public async Task CollageSources_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "collagesources-" + Path.GetFileName(_factory.Root));

        var colors = new[] { SKColors.SteelBlue, SKColors.IndianRed, SKColors.SeaGreen };
        for (var i = 0; i < 3; i++)
        {
            var folder = $"movies/Source Movie {i + 1} (201{i})";
            OfflineLibraries.Write(root, $"{folder}/Source Movie {i + 1} (201{i}).mkv");
            OfflineLibraries.Write(root, $"{folder}/poster.jpg", Jpeg(200, 300, colors[i]));
        }

        OfflineLibraries.Write(root, "shows/Posted Show/poster.jpg", Jpeg(200, 300, SKColors.Goldenrod));
        OfflineLibraries.Write(root, "shows/Posted Show/Season 01/Posted Show S01E01.mkv");
        OfflineLibraries.Write(root, "shows/Posted Show/Season 01/Posted Show S01E02.mkv");
        OfflineLibraries.Write(root, "shows/Bare Show/Season 01/Bare Show S01E01.mkv");
        OfflineLibraries.Write(root, "music/Cover Artist/Cover Album/folder.jpg", Jpeg(300, 300, SKColors.DarkOrchid));
        OfflineLibraries.Write(root, "music/Cover Artist/Cover Album/01 - First.mp3");
        OfflineLibraries.Write(root, "music/Cover Artist/Cover Album/02 - Second.mp3");
        OfflineLibraries.Write(root, "mixed/Mixed Clip/Mixed Clip.mkv");
        OfflineLibraries.Write(root, "mixed/Mixed Clip/poster.jpg", Jpeg(200, 300, SKColors.SlateGray));

        OfflineLibraries.DisableRemoteFetchers(_factory, Dynamic);
        await OfflineLibraries.AddAsync(_factory, client, "Source Movies", "movies", Path.Combine(root, "movies"), imageFetchers: [Dynamic]);
        await OfflineLibraries.AddAsync(_factory, client, "Source Shows", "tvshows", Path.Combine(root, "shows"), imageFetchers: [Dynamic]);
        await OfflineLibraries.AddAsync(_factory, client, "Source Music", "music", Path.Combine(root, "music"), imageFetchers: [Dynamic]);
        await OfflineLibraries.AddAsync(_factory, client, "Source Mixed", null, Path.Combine(root, "mixed"), imageFetchers: [Dynamic]);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var items = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Episode,Audio&fields=Path&enableImages=false", token))!["Items"]!.AsArray()
            .OfType<JsonObject>()
            .Where(i => i["Path"]?.GetValue<string>().StartsWith(root, StringComparison.Ordinal) == true)
            .ToList();
        string[] Ids(string pathPart) => [.. items.Where(i => i["Path"]!.GetValue<string>().Contains(pathPart, StringComparison.Ordinal)).Select(i => i["Id"]!.GetValue<string>())];

        async Task<string> PlaylistAsync(string name, string mediaType, string[] ids)
        {
            using var response = await client.PostAsync(new Uri("/Playlists", UriKind.Relative), new StringContent($$"""{"Name":"{{name}}","Ids":[{{string.Join(",", ids.Select(i => $"\"{i}\""))}}],"UserId":"{{user}}","MediaType":"{{mediaType}}"}""", Encoding.UTF8, "application/json"), token);
            return JsonNode.Parse(await response.Content.ReadAsStringAsync(token))!["Id"]!.GetValue<string>();
        }

        var postedEpisodes = await PlaylistAsync("Posted Episodes", "Video", Ids("Posted Show"));
        var bareEpisodes = await PlaylistAsync("Bare Episodes", "Video", Ids("Bare Show"));
        var songs = await PlaylistAsync("Covered Songs", "Audio", Ids("Cover Album"));

        // The movie and TV libraries grouped with the mixed one into one view each, and the folder view.
        var folders = JsonNode.Parse(await client.GetStringAsync("/Library/VirtualFolders", token))!.AsArray().ToDictionary(f => f!["Name"]!.GetValue<string>(), f => f!["ItemId"]!.GetValue<string>());
        var configuration = JsonNode.Parse(await client.GetStringAsync($"/Users/{user}", token))!["Configuration"]!.AsObject();
        configuration["GroupedFolders"] = new JsonArray(folders["Source Movies"], folders["Source Shows"], folders["Source Mixed"]);
        using (await client.PostAsync(new Uri($"/Users/Configuration?userId={user}", UriKind.Relative), new StringContent(configuration.ToJsonString(), Encoding.UTF8, "application/json"), token))
        {
        }

        var system = JsonNode.Parse(await client.GetStringAsync("/System/Configuration", token))!.AsObject();
        system["EnableFolderView"] = true;
        using (await client.PostAsync(new Uri("/System/Configuration", UriKind.Relative), new StringContent(system.ToJsonString(), Encoding.UTF8, "application/json"), token))
        {
        }

        var views = JsonNode.Parse(await client.GetStringAsync($"/UserViews?userId={user}", token))!["Items"]!.AsArray().OfType<JsonObject>().ToList();
        recorder.Note("views: " + string.Join(", ", views.Select(v => $"{v["Name"]} ({v["Type"]}, {v["CollectionType"]})")));
        string? View(string collectionType) => views.FirstOrDefault(v => v["Type"]?.ToString() == "UserView" && v["CollectionType"]?.ToString() == collectionType)?["Id"]?.GetValue<string>();

        var targets = new (string Name, string? Id)[]
        {
            ("the playlist of episodes whose series has a poster", postedEpisodes),
            ("the playlist of episodes whose series has none", bareEpisodes),
            ("the playlist of songs whose album has a cover", songs),
            ("the grouped movie view", View("movies")),
            ("the grouped TV view", View("tvshows")),
            ("the folder view", View("folders")),
            ("the playlists view", View("playlists")),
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

        recorder.Verify(Suite, "collage-sources");
    }

#pragma warning disable CA1034 // Nested types should not be visible: the fixture belongs to this suite alone.
    /// <summary>
    /// The acceptance server of this suite alone, as it groups views and turns the folder view on.
    /// </summary>
    public sealed class CollageSourcesFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034
}
