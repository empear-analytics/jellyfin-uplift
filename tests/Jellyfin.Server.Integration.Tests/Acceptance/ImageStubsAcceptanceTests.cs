using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Drawing;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;
using MediaBrowser.Model.Providers;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Remote images of items that are not files: a genre and a studio refreshed with an image
/// provider of the suite's own keep the images' addresses until they are served, and an
/// artist's images are downloaded; the provider fails for a second studio. A dynamic image
/// provider of the suite's own offers the studio a primary image by its address (it is not
/// asked) and fails for the genre's banner. A movie's poster is replaced on disk by a larger one
/// after it was served, and the movie refreshed. Recorded: the images each item ends up with,
/// what the providers were asked, and the stored images served.
/// </summary>
public sealed class ImageStubsAcceptanceTests : IClassFixture<ImageStubsAcceptanceTests.ImageStubsFactory>
{
    private const string Suite = "ImageStubs";

    private readonly ImageStubsFactory _factory;

    public ImageStubsAcceptanceTests(ImageStubsFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ImageStubs_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client) { MaskEtags = true };
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "imagestubs-" + Path.GetFileName(_factory.Root));

        OfflineLibraries.Write(root, "movies/Stubbed (2020)/Stubbed (2020).mkv", "not real media");
        OfflineLibraries.Write(root, "movies/Stubbed (2020)/Stubbed (2020).nfo", "<movie><title>Stubbed</title><year>2020</year><genre>Stub Genre</genre><studio>Stub Studio</studio><studio>Broken Studio</studio></movie>");
        OfflineLibraries.Write(root, "movies/Stubbed (2020)/poster.png", StubImageProvider.Png(60, 90));
        OfflineLibraries.Write(root, "music/Stub Artist/Album/01 - Song.flac", TaggedAudioAcceptanceTests.Flac([("TITLE", "Song"), ("ARTIST", "Stub Artist"), ("ALBUMARTIST", "Stub Artist"), ("ALBUM", "Album")]));
        foreach (var name in new[] { "primary.png", "backdrop-0.png", "backdrop-1.png", "logo.png" })
        {
            UpstreamStub.Files["stub-" + name] = (StubImageProvider.Png(name == "logo.png" ? 40 : 64, 36), "image/png");
        }

        // The providers are the suite's own, so the server does not find them on its own: they
        // are added to this server's providers only.
        var host = _factory.Services.GetRequiredService<IServerApplicationHost>();
        _factory.Services.GetRequiredService<IProviderManager>().AddParts(
            [.. host.GetExports<IImageProvider>(), new StubImageProvider(), new AddressImageProvider()],
            host.GetExports<IMetadataService>(),
            host.GetExports<IMetadataProvider>(),
            host.GetExports<IMetadataSaver>(),
            host.GetExports<IExternalId>(),
            host.GetExports<IExternalUrlProvider>());
        OfflineLibraries.DisableRemoteFetchers(_factory, StubImageProvider.ProviderName);
        await OfflineLibraries.AddAsync(_factory, client, "Stub Movies", "movies", Path.Combine(root, "movies"));
        await OfflineLibraries.AddAsync(_factory, client, "Stub Music", "music", Path.Combine(root, "music"), imageFetchers: [StubImageProvider.ProviderName]);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var movie = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie&fields=Path", token))!["Items"]!.AsArray()
            .First(i => i!["Path"]!.GetValue<string>().StartsWith(root, StringComparison.Ordinal))!["Id"]!.GetValue<string>();
        var genre = JsonNode.Parse(await client.GetStringAsync("/Genres/Stub%20Genre", token))!["Id"]!.GetValue<string>();
        var studio = JsonNode.Parse(await client.GetStringAsync("/Studios/Stub%20Studio", token))!["Id"]!.GetValue<string>();
        var artist = JsonNode.Parse(await client.GetStringAsync("/Artists/Stub%20Artist", token))!["Id"]!.GetValue<string>();
        var broken = JsonNode.Parse(await client.GetStringAsync("/Studios/Broken%20Studio", token))!["Id"]!.GetValue<string>();
        var items = new (string Name, string Id)[] { ("genre", genre), ("studio", studio), ("broken studio", broken), ("artist", artist) };

        async Task NoteAsync(string title, IEnumerable<(string Name, string Id)> which)
        {
            recorder.Note("-- " + title);
            foreach (var (name, id) in which)
            {
                var images = JsonNode.Parse(await client.GetStringAsync($"/Items/{id}/Images", token))!.AsArray();
                var shown = images
                    .Select(i => $"{i!["ImageType"]}[{i["ImageIndex"]?.GetValue<int>() ?? 0}] {i["Width"]}x{i["Height"]} {Shown(i["Path"]!.GetValue<string>())}")
                    .Order(StringComparer.Ordinal);
                recorder.Note($"{name}: {(images.Count == 0 ? "no images" : string.Join(", ", shown))}");
            }

            foreach (var (key, queue) in StubImageProvider.Calls.OrderBy(c => c.Key, StringComparer.Ordinal))
            {
                recorder.Note($"  asked for {key}: {string.Join(", ", queue)}");
            }

            StubImageProvider.Calls.Clear();
        }

        string Shown(string path)
            => path.StartsWith("http", StringComparison.Ordinal) ? path : (path.StartsWith(root, StringComparison.Ordinal) ? "<media>/" : "<data>/") + Path.GetExtension(path);

        await NoteAsync("after the scan", items);
        foreach (var (name, id) in items)
        {
            await recorder.SendAsync(HttpMethod.Post, $"/Items/{id}/Refresh?metadataRefreshMode=FullRefresh&imageRefreshMode=FullRefresh&replaceAllImages=true");
            await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
        }

        await NoteAsync("after refreshing them, replacing images", items);

        foreach (var url in new[] { "/Genres/Stub%20Genre/Images/Primary", "/Genres/Stub%20Genre/Images/Backdrop/1", "/Studios/Stub%20Studio/Images/Primary", "/Artists/Stub%20Artist/Images/Primary" })
        {
            using var response = await client.GetAsync(new Uri(url, UriKind.Relative), token);
            var bytes = await response.Content.ReadAsByteArrayAsync(token);
            recorder.Note($"{url}: {(int)response.StatusCode}, {(response.IsSuccessStatusCode ? $"{SKBitmap.DecodeBounds(bytes).Width}x{SKBitmap.DecodeBounds(bytes).Height} {response.Content.Headers.ContentType}" : bytes.Length + " bytes")}");
        }

        await NoteAsync("after serving them", items);

        // The poster is measured once served; a newer file of another size is measured again.
        using (var served = await client.GetAsync(new Uri($"/Items/{movie}/Images/Primary", UriKind.Relative), token))
        {
            recorder.Note($"movie poster served: {(int)served.StatusCode}");
        }

        await NoteAsync("the movie, after its poster was served", [("movie", movie)]);
        var poster = Path.Combine(root, "movies", "Stubbed (2020)", "poster.png");
        await File.WriteAllBytesAsync(poster, StubImageProvider.Png(120, 180), token);
        File.SetLastWriteTimeUtc(poster, DateTime.UtcNow.AddMinutes(5));
        await recorder.SendAsync(HttpMethod.Post, $"/Items/{movie}/Refresh?metadataRefreshMode=FullRefresh&imageRefreshMode=FullRefresh");
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
        await NoteAsync("the movie, after its poster changed on disk and a refresh", [("movie", movie)]);

        recorder.Verify(Suite, "flow-image-stubs");
    }

#pragma warning disable CA1034 // Nested types should not be visible: the fixture belongs to this suite alone.
    /// <summary>
    /// The acceptance server of this suite alone, as the suite adds image providers to it.
    /// </summary>
    public sealed class ImageStubsFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034

    /// <summary>
    /// A remote image provider for genres, studios and artists, whose images the upstream stub serves.
    /// </summary>
    internal sealed class StubImageProvider : IRemoteImageProvider
    {
        public const string ProviderName = "Stub Images";

        public static ConcurrentDictionary<string, ConcurrentQueue<string>> Calls { get; } = new(StringComparer.Ordinal);

        public string Name => ProviderName;

        public bool Supports(BaseItem item) => item is Genre or Studio or MusicArtist;

        public IEnumerable<ImageType> GetSupportedImages(BaseItem item) => [ImageType.Primary, ImageType.Backdrop];

        public Task<IEnumerable<RemoteImageInfo>> GetImages(BaseItem item, CancellationToken cancellationToken)
        {
            Calls.GetOrAdd(item.Name, _ => new ConcurrentQueue<string>()).Enqueue("images");
            if (item.Name == "Broken Studio")
            {
                throw new InvalidOperationException("The stub provider failed.");
            }

            IEnumerable<RemoteImageInfo> images =
            [
                new() { ProviderName = ProviderName, Type = ImageType.Primary, Url = UpstreamStub.FilesUrl + "stub-primary.png", Width = 64, Height = 36 },
                new() { ProviderName = ProviderName, Type = ImageType.Backdrop, Url = UpstreamStub.FilesUrl + "stub-backdrop-0.png", Width = 64, Height = 36 },
                new() { ProviderName = ProviderName, Type = ImageType.Backdrop, Url = UpstreamStub.FilesUrl + "stub-backdrop-1.png", Width = 64, Height = 36 },
            ];
            return Task.FromResult(images);
        }

        public Task<HttpResponseMessage> GetImageResponse(string url, CancellationToken cancellationToken)
        {
            var name = url[(url.LastIndexOf('/') + 1)..];
            Calls.GetOrAdd("download", _ => new ConcurrentQueue<string>()).Enqueue(name);
            var content = new ByteArrayContent(Png(64, 36));
            content.Headers.ContentType = new MediaTypeHeaderValue("image/png");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content, RequestMessage = new HttpRequestMessage(HttpMethod.Get, url) });
        }

        public static byte[] Png(int width, int height)
        {
            using var bitmap = new SKBitmap(width, height);
            bitmap.Erase(new SKColor((byte)(width % 251), (byte)(height % 251), 200));
            using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            return data.ToArray();
        }
    }

    /// <summary>
    /// A dynamic image provider: it gives a studio a primary image by its address, and fails for a genre's banner.
    /// </summary>
    internal sealed class AddressImageProvider : IDynamicImageProvider
    {
        public string Name => "Address Images";

        public bool Supports(BaseItem item) => item is Genre or Studio;

        public IEnumerable<ImageType> GetSupportedImages(BaseItem item) => item is Studio ? [ImageType.Primary] : [ImageType.Banner];

        public Task<DynamicImageResponse> GetImage(BaseItem item, ImageType type, CancellationToken cancellationToken)
        {
            StubImageProvider.Calls.GetOrAdd(item.Name, _ => new ConcurrentQueue<string>()).Enqueue("dynamic " + type);
            if (item is Genre)
            {
                throw new InvalidOperationException("The address provider failed.");
            }

            return Task.FromResult(new DynamicImageResponse { HasImage = true, Path = UpstreamStub.FilesUrl + "stub-logo.png", Protocol = MediaProtocol.Http, Format = ImageFormat.Png });
        }
    }
}
