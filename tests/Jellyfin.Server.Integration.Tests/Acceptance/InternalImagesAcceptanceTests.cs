using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Which items take images from their folder in the server's internal metadata folder: a movie
/// of a library that saves no local metadata, a movie of one that does, a song, a photo album
/// and a photo of libraries that do, and a movie with no such folder. Images are put in each
/// folder and the items refreshed. Recorded: each item's image types, and whether each image is
/// from the internal folder.
/// </summary>
/// <remarks>
/// A class of its own, with libraries of its own, and no remote fetcher.
/// </remarks>
public sealed class InternalImagesAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "InternalImages";

    // A 1x1 PNG.
    private static readonly byte[] _png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    private readonly AcceptanceApplicationFactory _factory;

    public InternalImagesAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task InternalImages_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "internal-images-" + Path.GetFileName(_factory.Root));

        OfflineLibraries.Write(root, "plain/Inner Poster (2001)/Inner Poster (2001).mkv");
        OfflineLibraries.Write(root, "plain/No Folder (2003)/No Folder (2003).mkv");
        OfflineLibraries.Write(root, "local/Local Saver (2002)/Local Saver (2002).mkv");
        OfflineLibraries.Write(root, "music/Artist/Album/01 - Song.flac", TaggedAudioAcceptanceTests.Flac([("TITLE", "Song"), ("ARTIST", "Artist"), ("ALBUM", "Album")]));
        OfflineLibraries.Write(root, "photos/Album One/photo.png", _png);

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Internal Plain", "movies", Path.Combine(root, "plain"));
        await OfflineLibraries.AddAsync(_factory, client, "Internal Local", "movies", Path.Combine(root, "local"), saveLocalMetadata: true);
        await OfflineLibraries.AddAsync(_factory, client, "Internal Music", "music", Path.Combine(root, "music"), saveLocalMetadata: true);
        await OfflineLibraries.AddAsync(_factory, client, "Internal Photos", "homevideos", Path.Combine(root, "photos"), saveLocalMetadata: true);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var items = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie,Audio,PhotoAlbum,Photo&fields=Path", token))!["Items"]!.AsArray()
            .OfType<JsonObject>()
            .Where(m => m["Path"]?.GetValue<string>().StartsWith(root, StringComparison.Ordinal) == true)
            .OrderBy(m => m["Type"]!.GetValue<string>(), StringComparer.Ordinal)
            .ThenBy(m => m["Name"]!.GetValue<string>(), StringComparer.Ordinal)
            .ToList();
        recorder.Note("items: " + string.Join(", ", items.Select(i => $"{i["Type"]} {i["Name"]}")));

        var library = _factory.Services.GetRequiredService<ILibraryManager>();
        string InternalPath(string id) => library.GetItemById(Guid.Parse(id))!.GetInternalMetadataPath();
        foreach (var item in items.Where(i => i["Name"]!.GetValue<string>() != "No Folder (2003)"))
        {
            var folder = InternalPath(item["Id"]!.GetValue<string>());
            Directory.CreateDirectory(folder);
            await File.WriteAllBytesAsync(Path.Combine(folder, "poster.png"), _png, token);
            await File.WriteAllBytesAsync(Path.Combine(folder, "backdrop.png"), _png, token);

            // A song is in a folder of its own kind (mixed), so its image is named after its file.
            if (item["Type"]!.GetValue<string>() == "Audio")
            {
                await File.WriteAllBytesAsync(Path.Combine(folder, Path.GetFileNameWithoutExtension(item["Path"]!.GetValue<string>()) + ".png"), _png, token);
            }
        }

        foreach (var item in items)
        {
            var id = item["Id"]!.GetValue<string>();
            await _factory.WhileRefreshingAsync(async () =>
            {
                using var response = await client.PostAsync(new Uri($"/Items/{id}/Refresh?metadataRefreshMode=Default&imageRefreshMode=Default", UriKind.Relative), null, token);
                response.EnsureSuccessStatusCode();
            });
        }

        foreach (var item in items)
        {
            var id = item["Id"]!.GetValue<string>();
            var folder = InternalPath(id);
            using var response = await client.GetAsync(new Uri($"/Items/{id}/Images", UriKind.Relative), token);
            var images = JsonNode.Parse(await response.Content.ReadAsStringAsync(token))!.AsArray()
                .Select(i => $"{i!["ImageType"]} from {(i["Path"]?.GetValue<string>().StartsWith(folder, StringComparison.Ordinal) == true ? "the internal folder" : "elsewhere")}")
                .Order(StringComparer.Ordinal);
            recorder.Note($"{item["Type"]} {item["Name"]}: {(int)response.StatusCode}, images [{string.Join(", ", images)}]");
        }

        recorder.Verify(Suite, "flow-internal-images");
    }
}
