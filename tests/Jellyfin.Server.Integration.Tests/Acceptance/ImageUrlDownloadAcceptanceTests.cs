using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Common.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// What the server does with an image it is told to download from a web address, by what the
/// address answers: an image, an image without a content type from an image cache, generic bytes
/// from an address ending in .jpg, nothing typed from an address with a query, a web page, a
/// missing file, and nothing typed from an address without an extension; and the same address
/// asked for twice in a row. Recorded: the status of each download, the backdrops the movie has
/// after it, and how often the server asked the web for each address.
/// </summary>
/// <remarks>
/// The web is a stand-in: the server's default HTTP client answers from this suite, by the first
/// segment of the address's path. The movie is not real media.
/// </remarks>
public sealed class ImageUrlDownloadAcceptanceTests : IClassFixture<ImageUrlDownloadAcceptanceTests.ImageUrlDownloadFactory>
{
    private const string Suite = "ImageUrlDownload";

    // A 1x1 PNG.
    private static readonly byte[] _png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    private readonly ImageUrlDownloadFactory _factory;

    public ImageUrlDownloadAcceptanceTests(ImageUrlDownloadFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ImageUrlDownload_MatchRecording()
    {
        // A rerun in the same process counts its own requests only.
        StandInWeb.Calls.Clear();

        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "imageurl-" + Path.GetFileName(_factory.Root));
        OfflineLibraries.Write(root, "Fetched (2005)/Fetched (2005).mkv");
        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Fetched Movies", "movies", root);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
        var movie = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie&fields=Path", token))!["Items"]!.AsArray()
            .First(m => m!["Path"]!.GetValue<string>().StartsWith(root, StringComparison.Ordinal))!["Id"]!.GetValue<string>();

        foreach (var (title, url) in new[]
        {
            ("an image", "https://web.acceptance.invalid/png/backdrop.png"),
            ("the same image again", "https://web.acceptance.invalid/png/backdrop.png"),
            ("untyped bytes from an image cache", "https://web.acceptance.invalid/untyped/imagecache/icon"),
            ("generic bytes from a .jpg address", "https://web.acceptance.invalid/octet/backdrop.jpg"),
            ("untyped bytes from a .png address with a query", "https://web.acceptance.invalid/untyped/backdrop.png?size=large"),
            ("a web page", "https://web.acceptance.invalid/html/page.png"),
            ("a missing file", "https://web.acceptance.invalid/missing/backdrop.png"),
            ("untyped bytes from an address without an extension", "https://web.acceptance.invalid/untyped/backdrop"),
        })
        {
            using var response = await client.PostAsync(new Uri($"/Items/{movie}/RemoteImages/Download?type=Backdrop&imageUrl={Uri.EscapeDataString(url)}", UriKind.Relative), null, token);
            var item = JsonNode.Parse(await client.GetStringAsync($"/Items/{movie}?userId={user}", token))!;
            recorder.Note($"{title}: {(int)response.StatusCode}, backdrops {item["BackdropImageTags"]?.AsArray().Count ?? 0}, asked the web {(StandInWeb.Calls.TryGetValue(url, out var calls) ? calls : 0)} times");
        }

        recorder.Verify(Suite, "image-url-download");
    }

#pragma warning disable CA1034 // Nested types should not be visible: the fixture belongs to this suite alone.
    /// <summary>
    /// The acceptance server of this suite alone, as its default HTTP client answers from the stand-in web.
    /// </summary>
    public sealed class ImageUrlDownloadFactory : AcceptanceApplicationFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services =>
                services.AddHttpClient(NamedClient.Default).ConfigurePrimaryHttpMessageHandler(() => new StandInWeb()));
        }
    }
#pragma warning restore CA1034

    /// <summary>
    /// Answers each address by the first segment of its path: png, octet, untyped, html or missing.
    /// </summary>
    private sealed class StandInWeb : HttpMessageHandler
    {
        public static ConcurrentDictionary<string, int> Calls { get; } = new(StringComparer.Ordinal);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.ToString();
            Calls.AddOrUpdate(url, 1, (_, n) => n + 1);
            var kind = request.RequestUri.AbsolutePath.Trim('/').Split('/')[0];
            if (kind == "missing")
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = request, Content = new ByteArrayContent([]) });
            }

            var content = kind == "html" ? new ByteArrayContent("<html></html>"u8.ToArray()) : new ByteArrayContent(_png);
            content.Headers.ContentType = kind switch
            {
                "png" => new MediaTypeHeaderValue("image/png"),
                "octet" => new MediaTypeHeaderValue("application/octet-stream"),
                "html" => new MediaTypeHeaderValue("text/html"),
                _ => null,
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request, Content = content });
        }
    }
}
