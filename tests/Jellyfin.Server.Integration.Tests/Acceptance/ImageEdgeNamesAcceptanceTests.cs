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
/// Local images at the edges of how they are found: a movie with twenty numbered backdrops named
/// by its file name and one with twenty numbered backdrops without it; a movie whose poster file
/// is empty beside a folder image; a movie whose extrafanart folder has a folder inside it; a movie
/// with both logo and clearlogo, landscape and thumb images; a series whose second season has no
/// folder of its own, with images for it in the series folder. Recorded: each item's images by kind, with how
/// many there are and their file names in name order (the order of backdrops varies).
/// </summary>
/// <remarks>
/// Aimed at the cases the mutation run left open in the local image provider. A class of its
/// own, with libraries of its own, and no remote fetcher.
/// </remarks>
public sealed class ImageEdgeNamesAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "ImageEdgeNames";

    private readonly AcceptanceApplicationFactory _factory;

    public ImageEdgeNamesAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ImageEdgeNames_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "image-edge-names-" + Path.GetFileName(_factory.Root));
        var png = Png();

        void Image(string relative) => OfflineLibraries.Write(root, relative, png);

        OfflineLibraries.Write(root, "movies/Twenty (2020)/Twenty (2020).mkv");
        OfflineLibraries.Write(root, "movies/Plenty (2020)/Plenty (2020).mkv");
        for (var i = 1; i <= 20; i++)
        {
            Image($"movies/Twenty (2020)/Twenty (2020)-fanart-{i}.png");
            Image($"movies/Plenty (2020)/fanart-{i}.png");
        }

        OfflineLibraries.Write(root, "movies/Empty Poster (2020)/Empty Poster (2020).mkv");
        OfflineLibraries.Write(root, "movies/Empty Poster (2020)/poster.png", Array.Empty<byte>());
        Image("movies/Empty Poster (2020)/folder.png");

        OfflineLibraries.Write(root, "movies/Deep Fanart (2020)/Deep Fanart (2020).mkv");
        Image("movies/Deep Fanart (2020)/extrafanart/top.png");
        Image("movies/Deep Fanart (2020)/extrafanart/nested/deep.png");

        OfflineLibraries.Write(root, "movies/Logos (2020)/Logos (2020).mkv");
        foreach (var name in new[] { "logo", "clearlogo", "landscape", "thumb" })
        {
            Image($"movies/Logos (2020)/{name}.png");
        }

        OfflineLibraries.Write(root, "shows/Gap Show/Season 1/Gap Show S01E01.mkv");
        OfflineLibraries.Write(root, "shows/Gap Show/Gap Show S02E01.mkv");
        foreach (var name in new[] { "season02-poster", "season02-banner", "season01-landscape" })
        {
            Image($"shows/Gap Show/{name}.png");
        }

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Edge Movies", "movies", Path.Combine(root, "movies"));
        await OfflineLibraries.AddAsync(_factory, client, "Edge Shows", "tvshows", Path.Combine(root, "shows"));
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        string Shown(string path)
            => path.StartsWith(root, StringComparison.Ordinal)
                ? Path.GetRelativePath(root, path).Replace('\\', '/')
                : "<data>" + Path.GetExtension(path);

        async Task NoteImagesAsync(string label, string id)
        {
            var images = JsonNode.Parse(await client.GetStringAsync($"/Items/{id}/Images", token))!.AsArray()
                .OfType<JsonObject>()
                .GroupBy(i => i["ImageType"]!.GetValue<string>())
                .OrderBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => $"{g.Key} ({g.Count()}): {string.Join(", ", g.Select(i => Shown(i["Path"]!.GetValue<string>())).Order(StringComparer.Ordinal))}");
            recorder.Note($"{label}: {string.Join("; ", images.DefaultIfEmpty("no images"))}");
        }

        var items = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie,Series,Season&fields=Path", token))!["Items"]!.AsArray()
            .OfType<JsonObject>()
            .Where(i => i["Path"]?.GetValue<string>().StartsWith(root, StringComparison.Ordinal) == true || (i["Type"]!.GetValue<string>() == "Season" && i["SeriesName"]?.GetValue<string>() == "Gap Show"))
            .OrderBy(i => i["Type"]!.GetValue<string>(), StringComparer.Ordinal)
            .ThenBy(i => i["Name"]!.GetValue<string>(), StringComparer.Ordinal)
            .ToList();
        foreach (var item in items)
        {
            await NoteImagesAsync($"{item["Type"]} {item["Name"]}", item["Id"]!.GetValue<string>());
        }

        recorder.Verify(Suite, "flow-image-edge-names");
    }

    private static byte[] Png()
    {
        using var bitmap = new SKBitmap(32, 18);
        bitmap.Erase(SKColors.Teal);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}
