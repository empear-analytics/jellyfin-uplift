using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Where uploaded images are saved in libraries that save metadata next to the media: a movie in
/// its own folder, two movies sharing a folder, a series with a season and its specials, an
/// episode, an album and its artist, under the legacy naming and then the Kodi-compatible one
/// (with extra thumbs duplicated); then images deleted. The files next to the media are listed
/// after each step.
/// </summary>
public sealed class ImageSavingAcceptanceTests : IClassFixture<ImageSavingAcceptanceTests.ImageSavingFactory>
{
    private const string Suite = "ImageSaving";

    private const string PngType = "image/png";

    // A 1x1 PNG, base64 as the image endpoints take it.
    private const string Png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==";

    private readonly ImageSavingFactory _factory;

    public ImageSavingAcceptanceTests(ImageSavingFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ImageSaving_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client) { MaskEtags = true };
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "imagesaving-" + Path.GetFileName(_factory.Root));
        var media = new HashSet<string>(StringComparer.Ordinal)
        {
            "movies/Folder Movie (2001)/Folder Movie (2001).mkv",
            "movies/Mixed/One (2002).mkv",
            "movies/Mixed/Two (2003).mkv",
            "shows/Show T/Season 01/Show T - S01E01 - Pilot.mkv",
            "shows/Show T/Specials/Show T - S00E01 - Extra.mkv",
        };
        foreach (var file in media)
        {
            OfflineLibraries.Write(root, file, "not real media");
        }

        media.Add("music/Band B/Record R/01 - Song.flac");
        OfflineLibraries.Write(root, "music/Band B/Record R/01 - Song.flac", "fLaC not really audio");

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Saving Movies", "movies", Path.Combine(root, "movies"), saveLocalMetadata: true);
        await OfflineLibraries.AddAsync(_factory, client, "Saving Shows", "tvshows", Path.Combine(root, "shows"), saveLocalMetadata: true);
        await OfflineLibraries.AddAsync(_factory, client, "Saving Music", "music", Path.Combine(root, "music"), saveLocalMetadata: true);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var all = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie,Series,Season,Episode,MusicAlbum,MusicArtist&fields=Path", token))!["Items"]!.AsArray();
        string IdOf(string relative)
        {
            var path = Path.Combine([root, .. relative.Split('/')]);
            return (all.FirstOrDefault(i => string.Equals(i!["Path"]?.GetValue<string>(), path, StringComparison.Ordinal))
                ?? throw new InvalidOperationException(relative + " not in " + string.Join(" | ", all.Select(i => $"{i!["Type"]} {i["Path"]}"))))!["Id"]!.GetValue<string>();
        }

        var items = new (string Name, string Id)[]
        {
            ("folder movie", IdOf("movies/Folder Movie (2001)/Folder Movie (2001).mkv")),
            ("mixed movie", IdOf("movies/Mixed/One (2002).mkv")),
            ("series", IdOf("shows/Show T")),
            ("season 1", IdOf("shows/Show T/Season 01")),
            ("specials", IdOf("shows/Show T/Specials")),
            ("episode", IdOf("shows/Show T/Season 01/Show T - S01E01 - Pilot.mkv")),
            ("album", IdOf("music/Band B/Record R")),
            ("artist", IdOf("music/Band B")),
        };

        void NoteFiles(string title)
        {
            recorder.Note("-- files after " + title);
            var files = Directory.GetFiles(root, "*", SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/'))
                .Where(f => !media.Contains(f))
                .Order(StringComparer.Ordinal);
            foreach (var file in files)
            {
                recorder.Note(file);
            }
        }

        async Task UploadAsync(string title, params string[] types)
        {
            recorder.Note("-- " + title);
            foreach (var (name, id) in items)
            {
                var results = new List<string>();
                foreach (var type in types)
                {
                    using var content = new StringContent(Png, Encoding.UTF8, PngType);
                    using var response = await client.PostAsync(new Uri($"/Items/{id}/Images/{type}", UriKind.Relative), content, token);
                    results.Add($"{type} {(int)response.StatusCode}");
                }

                recorder.Note($"{name}: {string.Join(", ", results)}");
            }
        }

        await UploadAsync("uploads with the legacy naming", "Primary", "Backdrop", "Backdrop", "BoxRear", "Thumb");
        NoteFiles("the legacy uploads");

        // The Kodi-compatible naming, with extra thumbs duplicated from the backdrops.
        var configuration = JsonNode.Parse(await client.GetStringAsync("/System/Configuration", token))!;
        configuration["ImageSavingConvention"] = "Compatible";
        using (var saved = await client.PostAsync(new Uri("/System/Configuration", UriKind.Relative), new StringContent(configuration.ToJsonString(), Encoding.UTF8, "application/json"), token))
        {
            recorder.Note($"convention saved: {(int)saved.StatusCode}");
        }

        using (var saved = await client.PostAsync(
            new Uri("/System/Configuration/xbmcmetadata", UriKind.Relative),
            new StringContent($"{{\"UserId\":\"{user}\",\"ReleaseDateFormat\":\"yyyy-MM-dd\",\"SaveImagePathsInNfo\":false,\"EnablePathSubstitution\":false,\"EnableExtraThumbsDuplication\":true}}", Encoding.UTF8, "application/json"),
            token))
        {
            recorder.Note($"extra thumbs saved: {(int)saved.StatusCode}");
        }

        await UploadAsync("uploads with the compatible naming", "Primary", "Backdrop", "Backdrop", "Thumb", "Banner", "Logo", "Art", "Disc");
        NoteFiles("the compatible uploads");

        // Images removed: the primary images, and every backdrop of the two movies.
        recorder.Note("-- deletions");
        foreach (var (name, id) in items)
        {
            using var response = await client.DeleteAsync(new Uri($"/Items/{id}/Images/Primary", UriKind.Relative), token);
            recorder.Note($"{name}: Primary {(int)response.StatusCode}");
        }

        foreach (var (name, id) in items.Take(2))
        {
            var images = JsonNode.Parse(await client.GetStringAsync($"/Items/{id}/Images", token))!.AsArray();
            var backdrops = images.Count(i => i!["ImageType"]!.GetValue<string>() == "Backdrop");
            for (var index = backdrops - 1; index >= 0; index--)
            {
                using var response = await client.DeleteAsync(new Uri($"/Items/{id}/Images/Backdrop/{index}", UriKind.Relative), token);
                recorder.Note($"{name}: Backdrop {index} {(int)response.StatusCode}");
            }
        }

        NoteFiles("the deletions");

        recorder.Verify(Suite, "flow-image-saving");
    }

#pragma warning disable CA1034 // The suite's xUnit class fixture; nested to keep it with its only user
    /// <summary>
    /// The acceptance server of this suite alone, as it changes how images are named.
    /// </summary>
    public sealed class ImageSavingFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034
}
