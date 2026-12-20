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
/// Where the first images of items are saved next to the media under the Kodi-compatible naming:
/// the first and second backdrop of a movie in its own folder, of a movie sharing a folder, of a
/// season, of the specials and of a season without a folder; a primary image of the season without
/// a folder; and an image of a type the server has no file extension for. The files next to the
/// media are listed at the end.
/// </summary>
public sealed class ImageSavePathsAcceptanceTests : IClassFixture<ImageSavePathsAcceptanceTests.ImageSavePathsFactory>
{
    private const string Suite = "ImageSavePaths";

    // A 1x1 PNG, base64 as the image endpoints take it.
    private const string Png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==";

    private readonly ImageSavePathsFactory _factory;

    public ImageSavePathsAcceptanceTests(ImageSavePathsFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ImageSavePaths_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "imagesavepaths-" + Path.GetFileName(_factory.Root));
        var media = new HashSet<string>(StringComparer.Ordinal)
        {
            "movies/Alone (2004)/Alone (2004).mkv",
            "movies/Pair/Left (2005).mkv",
            "movies/Pair/Right (2006).mkv",
            "shows/Show P/Season 03/Show P - S03E01 - Third.mkv",
            "shows/Show P/Specials/Show P - S00E02 - Bonus.mkv",
            "shows/Flat Show/Flat Show - S02E01 - Flat.mkv",
        };
        foreach (var file in media)
        {
            OfflineLibraries.Write(root, file, "not real media");
        }

        var configuration = JsonNode.Parse(await client.GetStringAsync("/System/Configuration", token))!;
        configuration["ImageSavingConvention"] = "Compatible";
        using (var saved = await client.PostAsync(new Uri("/System/Configuration", UriKind.Relative), new StringContent(configuration.ToJsonString(), Encoding.UTF8, "application/json"), token))
        {
            recorder.Note($"compatible naming: {(int)saved.StatusCode}");
        }

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Path Movies", "movies", Path.Combine(root, "movies"), saveLocalMetadata: true);
        await OfflineLibraries.AddAsync(_factory, client, "Path Shows", "tvshows", Path.Combine(root, "shows"), saveLocalMetadata: true);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
        await SeriesNames.SettleAsync(_factory, client, user, Path.Combine(root, "shows"));

        var all = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie,Series,Season&fields=Path,ParentId,LocationType", token))!["Items"]!.AsArray()
            .OfType<JsonObject>()
            .ToList();
        string IdOfPath(string relative)
        {
            var path = Path.Combine([root, .. relative.Split('/')]);
            return (all.FirstOrDefault(i => string.Equals(i["Path"]?.GetValue<string>(), path, StringComparison.Ordinal))
                ?? throw new InvalidOperationException(relative + " not in " + string.Join(" | ", all.Select(i => $"{i["Type"]} {i["Path"]}"))))["Id"]!.GetValue<string>();
        }

        var flatShow = IdOfPath("shows/Flat Show");
        var flatSeason = all.FirstOrDefault(i => i["Type"]?.GetValue<string>() == "Season" && i["SeriesId"]?.GetValue<string>() == flatShow);
        recorder.Note($"season of the show without season folders: {(flatSeason is null ? "none" : $"{flatSeason["Name"]}, path {(flatSeason["Path"] is null ? "none" : "set")}, location {flatSeason["LocationType"]}")}");

        var items = new List<(string Name, string Id)>
        {
            ("movie in its own folder", IdOfPath("movies/Alone (2004)/Alone (2004).mkv")),
            ("movie sharing a folder", IdOfPath("movies/Pair/Left (2005).mkv")),
            ("season 3", IdOfPath("shows/Show P/Season 03")),
            ("specials", IdOfPath("shows/Show P/Specials")),
        };
        if (flatSeason is not null)
        {
            items.Add(("season without a folder", flatSeason["Id"]!.GetValue<string>()));
        }

        async Task<string> UploadAsync(string id, string type, string contentType)
        {
            using var content = new StringContent(Png, Encoding.UTF8, contentType);
            using var response = await client.PostAsync(new Uri($"/Items/{id}/Images/{type}", UriKind.Relative), content, token);
            return $"{type} {(int)response.StatusCode}";
        }

        foreach (var (name, id) in items)
        {
            recorder.Note($"{name}: {await UploadAsync(id, "Backdrop", "image/png")}, {await UploadAsync(id, "Backdrop", "image/png")}, {await UploadAsync(id, "Primary", "image/png")}");
        }

        recorder.Note($"movie in its own folder, a thumb of an unknown type: {await UploadAsync(items[0].Id, "Thumb", "image/x-acceptance-unknown")}");

        recorder.Note("-- files next to the media");
        foreach (var file in Directory.GetFiles(root, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/'))
            .Where(f => !media.Contains(f))
            .Order(StringComparer.Ordinal))
        {
            recorder.Note(file);
        }

        recorder.Verify(Suite, "flow-image-save-paths");
    }

#pragma warning disable CA1034 // Nested types should not be visible: the fixture belongs to this suite alone.
    /// <summary>
    /// The acceptance server of this suite alone, as it changes how images are named.
    /// </summary>
    public sealed class ImageSavePathsFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034
}
