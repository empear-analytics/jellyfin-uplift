using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Providers;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Remote images downloaded for movies during a scan and on refreshes: an image provider of the
/// suite's own offers images whose download succeeds, is missing (404), forbidden (403), fails
/// (500), cannot connect, comes back without an image content type, repeats another's bytes, or
/// is too narrow, and the provider itself can fail. The images each movie ends up with are noted,
/// with the downloads the server asked for.
/// </summary>
public sealed class ImageDownloadAcceptanceTests : IClassFixture<ImageDownloadAcceptanceTests.ImageDownloadFactory>
{
    private const string Suite = "ImageDownloads";

    private static readonly string[] _names = ["Plain", "Gone", "Broken", "Offline", "Octet", "Twins", "Failing", "Bare"];

    private readonly ImageDownloadFactory _factory;

    public ImageDownloadAcceptanceTests(ImageDownloadFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ImageDownloads_MatchRecording()
    {
        // A rerun in the same process starts from the first generation of images and no calls.
        AcceptanceImageProvider.Generation = 1;
        AcceptanceImageProvider.Calls.Clear();

        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client) { MaskEtags = true };
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "imagedownloads-" + Path.GetFileName(_factory.Root));
        foreach (var name in _names)
        {
            OfflineLibraries.Write(root, $"{name} (2020)/{name} (2020).mkv", "not real media");
        }

        // The provider is internal, so the server does not find it on its own: it is added to this
        // server's providers only.
        var host = _factory.Services.GetRequiredService<IServerApplicationHost>();
        _factory.Services.GetRequiredService<IProviderManager>().AddParts(
            [.. host.GetExports<IImageProvider>(), new AcceptanceImageProvider()],
            host.GetExports<IMetadataService>(),
            host.GetExports<IMetadataProvider>(),
            host.GetExports<IMetadataSaver>(),
            host.GetExports<IExternalId>(),
            host.GetExports<IExternalUrlProvider>());
        OfflineLibraries.DisableRemoteFetchers(_factory, AcceptanceImageProvider.ProviderName);
        await AddLibraryAsync(client, root, token);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var items = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie&fields=Path", token))!["Items"]!.AsArray();
        var ids = _names.ToDictionary(n => n, n => items.First(i => i!["Path"]!.GetValue<string>().StartsWith(Path.Combine(root, n + " (2020)"), StringComparison.Ordinal))!["Id"]!.GetValue<string>(), StringComparer.Ordinal);

        async Task NoteAsync(string title, params string[] names)
        {
            recorder.Note("-- " + title);
            foreach (var name in names.Length == 0 ? _names : names)
            {
                var images = JsonNode.Parse(await client.GetStringAsync($"/Items/{ids[name]}/Images", token))!.AsArray();
                var shown = images
                    .Select(i => $"{i!["ImageType"]}[{i["ImageIndex"]?.GetValue<int>() ?? 0}] {i["Width"]}x{i["Height"]} {Path.GetExtension(i["Path"]!.GetValue<string>())}")
                    .Order(StringComparer.Ordinal);
                recorder.Note($"{name}: {string.Join(", ", shown)}");
                var calls = AcceptanceImageProvider.Calls.TryRemove(name, out var queue) ? string.Join(", ", queue) : "none";
                recorder.Note($"  asked: {calls}");
            }
        }

        await NoteAsync("after the scan");

        // What the provider offers, as the server lists it.
        await recorder.SendAsync(HttpMethod.Get, $"/Items/{ids["Plain"]}/RemoteImages/Providers");
        await recorder.SendAsync(HttpMethod.Get, $"/Items/{ids["Plain"]}/RemoteImages?type=Backdrop&includeAllLanguages=true");
        await recorder.SendAsync(HttpMethod.Get, $"/Items/{ids["Plain"]}/RemoteImages?type=Primary&startIndex=1&limit=1");
        AcceptanceImageProvider.Calls.Clear();

        async Task RefreshAsync(string name, string query)
        {
            await recorder.SendAsync(HttpMethod.Post, $"/Items/{ids[name]}/Refresh?{query}");
            await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
        }

        // A refresh that does not replace images leaves a movie that has them alone.
        await RefreshAsync("Plain", "imageRefreshMode=Default");
        await NoteAsync("after a default refresh", "Plain");

        // The provider now offers other images; replacing all images and metadata starts over,
        // while replacing images only keeps the old backdrops until new ones have come.
        AcceptanceImageProvider.Generation = 2;
        await RefreshAsync("Plain", "metadataRefreshMode=FullRefresh&imageRefreshMode=FullRefresh&replaceAllMetadata=true&replaceAllImages=true");
        await RefreshAsync("Gone", "imageRefreshMode=FullRefresh&replaceAllImages=true");
        await RefreshAsync("Twins", "imageRefreshMode=FullRefresh&replaceAllImages=true");
        await RefreshAsync("Bare", "imageRefreshMode=FullRefresh&replaceAllImages=true");
        await NoteAsync("after replacing images", "Plain", "Gone", "Twins", "Bare");

        recorder.Verify(Suite, "flow-image-downloads");
    }

    private static async Task AddLibraryAsync(HttpClient client, string root, CancellationToken token)
    {
        var imageOptions = new object[]
        {
            new { Type = "Primary", Limit = 1, MinWidth = 0 },
            new { Type = "Logo", Limit = 1, MinWidth = 0 },
            new { Type = "Thumb", Limit = 1, MinWidth = 0 },
            new { Type = "Banner", Limit = 0, MinWidth = 0 },
            new { Type = "Backdrop", Limit = 3, MinWidth = 1280 },
        };
        var fetchers = new[] { AcceptanceImageProvider.ProviderName };
        var options = JsonSerializer.Serialize(new
        {
            LibraryOptions = new
            {
                EnableRealtimeMonitor = false,
                EnableChapterImageExtraction = false,
                ExtractChapterImagesDuringLibraryScan = false,
                EnableTrickplayImageExtraction = false,
                ExtractTrickplayImagesDuringLibraryScan = false,
                EnableEmbeddedTitles = false,
                MetadataSavers = Array.Empty<string>(),
                TypeOptions = new[]
                {
                    new { Type = "Movie", MetadataFetchers = Array.Empty<string>(), MetadataFetcherOrder = Array.Empty<string>(), ImageFetchers = fetchers, ImageFetcherOrder = fetchers, ImageOptions = imageOptions },
                },
            }
        });
        Directory.CreateDirectory(root);
        using var response = await client.PostAsync(
            $"/Library/VirtualFolders?name=Image%20Download%20Movies&collectionType=movies&paths={Uri.EscapeDataString(root)}",
            new StringContent(options, System.Text.Encoding.UTF8, "application/json"),
            token);
        response.EnsureSuccessStatusCode();
    }

#pragma warning disable CA1034 // The suite's xUnit class fixture; nested to keep it with its only user
    /// <summary>
    /// The acceptance server of this suite alone, as its image providers are changed.
    /// </summary>
    public sealed class ImageDownloadFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034

    /// <summary>
    /// Offers images for the movies by name. An image's url says what its download returns:
    /// <c>ok</c> a PNG of the given size, <c>404</c>, <c>403</c> and <c>500</c> that status,
    /// <c>throw</c> a failed connection, <c>octet</c> a PNG sent as application/octet-stream,
    /// <c>untyped</c> a PNG without a content type, and <c>twin</c> the same bytes every time.
    /// </summary>
    internal sealed class AcceptanceImageProvider : IRemoteImageProvider
    {
        public const string ProviderName = "Acceptance Images";

        public static ConcurrentDictionary<string, ConcurrentQueue<string>> Calls { get; } = new(StringComparer.Ordinal);

        public static int Generation { get; set; } = 1;

        public string Name => ProviderName;

        public bool Supports(BaseItem item) => item is Movie;

        public IEnumerable<ImageType> GetSupportedImages(BaseItem item)
            => [ImageType.Primary, ImageType.Logo, ImageType.Thumb, ImageType.Banner, ImageType.Backdrop];

        public Task<IEnumerable<RemoteImageInfo>> GetImages(BaseItem item, CancellationToken cancellationToken)
        {
            // Without metadata a movie keeps its folder's name, year included.
            var name = item.Name.Split(" (")[0];
            Calls.GetOrAdd(name, _ => new ConcurrentQueue<string>()).Enqueue("images");
            if (name == "Failing")
            {
                throw new InvalidOperationException("The provider failed.");
            }

            RemoteImageInfo Image(ImageType type, string label, int width, int height)
                => new() { ProviderName = ProviderName, Type = type, Url = $"https://images.acceptance.invalid/{name}/{label}-{width}x{height}.png", Width = width, Height = height };

            IEnumerable<RemoteImageInfo> images = (name, Generation) switch
            {
                ("Plain", 1) =>
                [
                    Image(ImageType.Primary, "ok", 60, 90),
                    Image(ImageType.Logo, "ok", 40, 10),
                    Image(ImageType.Thumb, "ok", 64, 36),
                    Image(ImageType.Banner, "ok", 100, 20),
                    Image(ImageType.Backdrop, "ok", 1920, 1080),
                    Image(ImageType.Backdrop, "ok", 800, 450),
                    Image(ImageType.Backdrop, "ok", 1280, 720),
                    Image(ImageType.Backdrop, "ok", 1600, 900),
                    Image(ImageType.Backdrop, "ok", 2560, 1440),
                ],
                ("Plain", _) =>
                [
                    Image(ImageType.Primary, "ok", 30, 45),
                    Image(ImageType.Backdrop, "ok", 1440, 810),
                ],
                ("Gone", 1) =>
                [
                    Image(ImageType.Primary, "404", 60, 90),
                    Image(ImageType.Primary, "ok", 61, 90),
                    Image(ImageType.Backdrop, "403", 1920, 1080),
                    Image(ImageType.Backdrop, "ok", 1921, 1080),
                ],
                ("Gone", _) =>
                [
                    Image(ImageType.Backdrop, "ok", 1300, 731),
                    Image(ImageType.Backdrop, "ok", 1400, 787),
                ],
                ("Broken", _) =>
                [
                    Image(ImageType.Primary, "500", 60, 90),
                    Image(ImageType.Primary, "ok", 62, 90),
                    Image(ImageType.Backdrop, "500", 1920, 1080),
                    Image(ImageType.Backdrop, "ok", 1922, 1080),
                ],
                ("Offline", _) =>
                [
                    Image(ImageType.Primary, "throw", 60, 90),
                    Image(ImageType.Primary, "ok", 63, 90),
                    Image(ImageType.Backdrop, "throw", 1920, 1080),
                    Image(ImageType.Backdrop, "ok", 1923, 1080),
                ],
                ("Octet", _) =>
                [
                    Image(ImageType.Primary, "octet", 60, 90),
                    Image(ImageType.Backdrop, "untyped", 1920, 1080),
                ],
                ("Twins", 1) =>
                [
                    Image(ImageType.Backdrop, "twin", 1920, 1080),
                    Image(ImageType.Backdrop, "twin", 1920, 1081),
                ],
                ("Twins", _) =>
                [
                    Image(ImageType.Backdrop, "twin", 1920, 1082),
                    Image(ImageType.Backdrop, "ok", 1500, 844),
                ],
                ("Bare", 1) => [],
                ("Bare", _) =>
                [
                    Image(ImageType.Backdrop, "ok", 1290, 726),
                ],
                _ => [],
            };
            return Task.FromResult(images);
        }

        public Task<HttpResponseMessage> GetImageResponse(string url, CancellationToken cancellationToken)
        {
            var uri = new Uri(url);
            var parts = uri.AbsolutePath.Trim('/').Split('/');
            var label = Path.GetFileNameWithoutExtension(parts[1]);
            Calls.GetOrAdd(parts[0], _ => new ConcurrentQueue<string>()).Enqueue(label);
            var kind = label[..label.IndexOf('-', StringComparison.Ordinal)];
            var size = label[(label.IndexOf('-', StringComparison.Ordinal) + 1)..].Split('x');
            var (width, height) = (int.Parse(size[0], System.Globalization.CultureInfo.InvariantCulture), int.Parse(size[1], System.Globalization.CultureInfo.InvariantCulture));
            if (kind == "throw")
            {
                throw new HttpRequestException("No connection.");
            }

            var response = new HttpResponseMessage(kind switch
            {
                "404" => HttpStatusCode.NotFound,
                "403" => HttpStatusCode.Forbidden,
                "500" => HttpStatusCode.InternalServerError,
                _ => HttpStatusCode.OK,
            })
            {
                RequestMessage = new HttpRequestMessage(HttpMethod.Get, uri),
            };
            if (response.IsSuccessStatusCode)
            {
                var content = new ByteArrayContent(kind == "twin" ? Png(16, 9) : Png(width, height));
                if (kind != "untyped")
                {
                    content.Headers.ContentType = new MediaTypeHeaderValue(kind == "octet" ? "application/octet-stream" : "image/png");
                }

                response.Content = content;
            }

            return Task.FromResult(response);
        }

        private static byte[] Png(int width, int height)
        {
            using var bitmap = new SKBitmap(width, height);
            bitmap.Erase(new SKColor((byte)(width % 251), (byte)(height % 251), 128));
            using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            return data.ToArray();
        }
    }
}
