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
/// Images uploaded to movies in a library that saves images next to the media, where that
/// cannot be done as asked: a movie whose folder holds a folder named like its poster file (the
/// poster goes to the server's data folder instead), an image of a type the server knows no file
/// extension for, a JPEG uploaded as image/jpeg, and an image saved while metadata files are
/// to be hidden. Recorded: each upload's answer and where each movie's images are.
/// </summary>
public sealed class ImageSaveFallbacksAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "ImageSaveFallbacks";

    private readonly AcceptanceApplicationFactory _factory;

    public ImageSaveFallbacksAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ImageSaveFallbacks_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "imagesavefallbacks-" + Path.GetFileName(_factory.Root));

        foreach (var name in new[] { "Blocked (2020)", "Unknown Type (2021)", "Jpeg (2022)", "Hidden (2023)" })
        {
            OfflineLibraries.Write(root, $"{name}/{name}.mkv");
        }

        Directory.CreateDirectory(Path.Combine(root, "Blocked (2020)", "folder.png"));

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Save Fallbacks", "movies", root, saveLocalMetadata: true);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var ids = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie&fields=Path", token))!["Items"]!.AsArray()
            .OfType<JsonObject>()
            .Where(m => m["Path"]!.GetValue<string>().StartsWith(root, StringComparison.Ordinal))
            .ToDictionary(m => m["Name"]!.GetValue<string>(), m => m["Id"]!.GetValue<string>(), StringComparer.Ordinal);

        async Task UploadAsync(string movie, string type, byte[] image, string contentType)
        {
            await _factory.WhileRefreshingAsync(async () =>
            {
                using var content = new StringContent(Convert.ToBase64String(image), Encoding.ASCII, contentType);
                using var response = await client.PostAsync(new Uri($"/Items/{ids[movie]}/Images/{type}", UriKind.Relative), content, token);
                recorder.Note($"{movie}, {type} as {contentType}: {(int)response.StatusCode}");
            });
        }

        await UploadAsync("Blocked (2020)", "Primary", Image(SKEncodedImageFormat.Png), "image/png");
        await UploadAsync("Unknown Type (2021)", "Primary", Image(SKEncodedImageFormat.Png), "image/x-unknown");
        await UploadAsync("Jpeg (2022)", "Primary", Image(SKEncodedImageFormat.Jpeg), "image/jpeg");

        var configuration = JsonNode.Parse(await client.GetStringAsync("/System/Configuration", token))!.AsObject();
        configuration["SaveMetadataHidden"] = true;
        using (var response = await client.PostAsync(new Uri("/System/Configuration", UriKind.Relative), new StringContent(configuration.ToJsonString(), Encoding.UTF8, "application/json"), token))
        {
            recorder.Note($"metadata files hidden: {(int)response.StatusCode}");
        }

        await UploadAsync("Hidden (2023)", "Backdrop", Image(SKEncodedImageFormat.Png), "image/png");

        configuration["SaveMetadataHidden"] = false;
        using (var response = await client.PostAsync(new Uri("/System/Configuration", UriKind.Relative), new StringContent(configuration.ToJsonString(), Encoding.UTF8, "application/json"), token))
        {
            recorder.Note($"metadata files no longer hidden: {(int)response.StatusCode}");
        }

        foreach (var (name, id) in ids.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            var images = JsonNode.Parse(await client.GetStringAsync($"/Items/{id}/Images", token))!.AsArray()
                .OfType<JsonObject>()
                .Select(i => i["Path"]!.GetValue<string>())
                .Select(p => p.StartsWith(root, StringComparison.Ordinal) ? Path.GetRelativePath(Path.Combine(root, name), p).Replace('\\', '/') : "<data>" + Path.GetExtension(p))
                .Order(StringComparer.Ordinal);
            var files = Directory.GetFileSystemEntries(Path.Combine(root, name))
                .Select(f => Path.GetFileName(f) + (Directory.Exists(f) ? "/" : string.Empty))
                .Where(f => !f.EndsWith(".nfo", StringComparison.Ordinal))
                .Order(StringComparer.Ordinal);
            recorder.Note($"{name}: images {string.Join(", ", images.DefaultIfEmpty("none"))}; in its folder: {string.Join(", ", files)}");
        }

        recorder.Verify(Suite, "flow-image-save-fallbacks");
    }

    private static byte[] Image(SKEncodedImageFormat format)
    {
        using var bitmap = new SKBitmap(60, 90);
        bitmap.Erase(SKColors.Coral);
        using var data = bitmap.Encode(format, 90);
        return data.ToArray();
    }
}
