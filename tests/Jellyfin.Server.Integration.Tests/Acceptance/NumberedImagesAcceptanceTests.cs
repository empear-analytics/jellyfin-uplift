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
/// Local images found by their numbers and names: a movie in a folder of its own with numbered
/// backdrops with gaps in their numbers (backdrop, backdrop1, backdrop3, backdrop5, backdrop7),
/// an extrafanart folder holding an empty file, and files whose names only start or end with
/// "poster"; two movies sharing a folder with numbered backdrops and posters by their file
/// names; and a series whose folder holds images for its seasons by the season's name, by its
/// number and for its specials. Recorded: each item's images in order, by file name.
/// </summary>
public sealed class NumberedImagesAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "NumberedImages";

    private readonly AcceptanceApplicationFactory _factory;

    public NumberedImagesAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task NumberedImages_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "numberedimages-" + Path.GetFileName(_factory.Root));
        var png = Png();

        void Image(string relative) => OfflineLibraries.Write(root, relative, png);

        OfflineLibraries.Write(root, "movies/Own Folder (2020)/Own Folder (2020).mkv");
        foreach (var name in new[] { "backdrop", "backdrop1", "backdrop3", "backdrop5", "backdrop7", "poster-old", "myposter", "extrafanart/one" })
        {
            Image($"movies/Own Folder (2020)/{name}.png");
        }

        OfflineLibraries.Write(root, "movies/Own Folder (2020)/extrafanart/empty.png", Array.Empty<byte>());

        OfflineLibraries.Write(root, "movies/Shared/First (2020).mkv");
        OfflineLibraries.Write(root, "movies/Shared/Second (2021).mkv");
        foreach (var name in new[] { "First (2020)-poster", "First (2020)-backdrop", "First (2020)-backdrop2", "First (2020)-backdrop4", "First (2020)-backdrop6", "Second (2021)-poster", "Second (2021)-backdrop1", "backdrop1" })
        {
            Image($"movies/Shared/{name}.png");
        }

        OfflineLibraries.Write(root, "shows/Painted Series/Season 1/Painted Series S01E01.mkv");
        OfflineLibraries.Write(root, "shows/Painted Series/Season 2/Painted Series S02E01.mkv");
        OfflineLibraries.Write(root, "shows/Painted Series/Specials/Painted Series S00E01.mkv");
        foreach (var name in new[] { "season1-poster", "season01-fanart", "season02-banner", "season2-landscape", "season-specials-poster", "specials-banner" })
        {
            Image($"shows/Painted Series/{name}.png");
        }

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Numbered Movies", "movies", Path.Combine(root, "movies"));
        await OfflineLibraries.AddAsync(_factory, client, "Numbered Shows", "tvshows", Path.Combine(root, "shows"));
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var items = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie,Series,Season&fields=Path", token))!["Items"]!.AsArray()
            .OfType<JsonObject>()
            .Where(i => i["Path"]?.GetValue<string>().StartsWith(root, StringComparison.Ordinal) == true)
            .OrderBy(i => i["Type"]!.GetValue<string>(), StringComparer.Ordinal)
            .ThenBy(i => i["Name"]!.GetValue<string>(), StringComparer.Ordinal);
        foreach (var item in items)
        {
            var images = JsonNode.Parse(await client.GetStringAsync($"/Items/{item["Id"]}/Images", token))!.AsArray()
                .OfType<JsonObject>()
                .OrderBy(i => i["ImageType"]!.GetValue<string>(), StringComparer.Ordinal)
                .ThenBy(i => i["ImageIndex"]?.GetValue<int>() ?? 0)
                .Select(i => $"{i["ImageType"]}[{i["ImageIndex"]?.GetValue<int>() ?? 0}] {Shown(i["Path"]!.GetValue<string>())}");
            recorder.Note($"{item["Type"]} {item["Name"]}: {string.Join(", ", images.DefaultIfEmpty("no images"))}");
        }

        string Shown(string path)
            => path.StartsWith(root, StringComparison.Ordinal)
                ? Path.GetRelativePath(root, path).Replace('\\', '/')
                : "<data>" + Path.GetExtension(path);

        recorder.Verify(Suite, "flow-numbered-images");
    }

    private static byte[] Png()
    {
        using var bitmap = new SKBitmap(32, 18);
        bitmap.Erase(SKColors.Plum);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}
