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
/// How images are delivered: the format chosen from the Accept header, the accept parameter and the
/// user agent; the caching headers with and without a tag, and the answers to If-None-Match,
/// If-Modified-Since and Cache-Control: no-cache; played and unplayed indicators at their edges;
/// images that are not there under each kind of route; and uploads that are refused (a content
/// type that is not an image, another user's profile image, a profile image without a user).
/// </summary>
public sealed class ImageDeliveryAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "ImageDelivery";

    // A 1x1 PNG, and the same base64 as the image endpoints take it.
    private const string PngBase64 = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==";

    // A 200x300 PNG of one colour, large enough that resizing it means encoding it again.
    private const string PosterBase64 = "iVBORw0KGgoAAAANSUhEUgAAAMgAAAEsCAIAAAAJmGvpAAACI0lEQVR42u3SQQkAAAgEwYtjJtMZ1RKCn4FJsGyqB85FAoyFsTAWGAtjYSwwFsbCWGAsjIWxwFgYC2OBsTAWxgJjYSyMBcbCWBgLjIWxMBYYC2NhLDAWxsJYYCyMhbHAWBgLY4GxMBbGAmNhLIwFxsJYGAuMhbEwFhgLY2EsMBbGwlhgLIyFscBYGAtjgbEwFsYCY2EsjAXGwlgYC4yFsTAWGAtjYSwwFsbCWGAsjIWxwFgYC2NhLBUwFsbCWGAsjIWxwFgYC2OBsTAWxgJjYSyMBcbCWBgLjIWxMBYYC2NhLDAWxsJYYCyMhbHAWBgLY4GxMBbGAmNhLIwFxsJYGAuMhbEwFhgLY2EsMBbGwlhgLIyFscBYGAtjgbEwFsYCY2EsjAXGwlgYC4yFsTAWGAtjYSwwFsbCWGAsjIWxwFgYC2OBsTAWxsJYKmAsjIWxwFgYC2OBsTAWxgJjYSyMBcbCWBgLjIWxMBYYC2NhLDAWxsJYYCyMhbHAWBgLY4GxMBbGAmNhLIwFxsJYGAuMhbEwFhgLY2EsMBbGwlhgLIyFscBYGAtjgbEwFsYCY2EsjAXGwlgYC4yFsTAWGAtjYSwwFsbCWGAsjIWxwFgYC2OBsTAWxgJjYSyMhbEkwFgYC2OBsTAWxgJjYSyMBcbCWBgLjIWxMBYYC2NhLDAWxsJYYCyMhbHAWBgLY4GxMBbGAmNhLIwFxsJYGAuMhbEwFhiLfwuJL5BI7LLnpQAAAABJRU5ErkJggg==";

    private const string Unknown = "0badc0de000040008000000000000001";

    private readonly AcceptanceApplicationFactory _factory;

    public ImageDeliveryAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ImageDelivery_MatchRecording()
    {
        using var admin = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, admin);
        var token = TestContext.Current.CancellationToken;
        var adminId = JsonNode.Parse(await admin.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        OfflineLibraries.DisableRemoteFetchers(_factory);
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "imagedelivery-" + Path.GetFileName(_factory.Root));
        OfflineLibraries.Write(root, "Pictured (2001)/Pictured (2001).mkv");
        OfflineLibraries.Write(root, "Pictured (2001)/poster.png", Convert.FromBase64String(PosterBase64));
        OfflineLibraries.Write(root, "Pictured (2001)/movie.nfo", "<movie><title>Pictured</title><year>2001</year><genre>Imagery</genre><studio>Image Works</studio><actor><name>Imaged Person</name></actor></movie>");
        await OfflineLibraries.AddAsync(_factory, admin, "Delivered Movies", "movies", root);
        await _factory.ScanLibraryAsync();
        var movie = JsonNode.Parse(await admin.GetStringAsync($"/Items?userId={adminId}&recursive=true&includeItemTypes=Movie&searchTerm=Pictured", token))!["Items"]![0]!;
        var id = movie["Id"]!.GetValue<string>();
        var tag = movie["ImageTags"]!["Primary"]!.GetValue<string>();

        async Task GetAsync(string title, string url, Action<HttpRequestMessage>? configure = null, HttpClient? client = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            configure?.Invoke(request);
            using var response = await (client ?? admin).SendAsync(request, token);
            var parts = new List<string> { ((int)response.StatusCode).ToString(System.Globalization.CultureInfo.InvariantCulture) };
            if (response.Content.Headers.ContentType is { } type)
            {
                parts.Add(type.MediaType!);
            }

            if (response.Headers.CacheControl is { } cache)
            {
                parts.Add("cache " + cache);
            }

            if (response.Headers.Pragma.Count > 0)
            {
                parts.Add("pragma " + string.Join(",", response.Headers.Pragma));
            }

            if (response.Headers.ETag is { } etag)
            {
                parts.Add(etag.Tag == $"\"{tag}\"" ? "etag of the tag" : "another etag");
            }

            if (response.Content.Headers.LastModified is not null)
            {
                parts.Add("last modified");
            }

            if (!response.IsSuccessStatusCode && response.Content.Headers.ContentType?.MediaType is "text/plain" or "application/json" or "application/problem+json")
            {
                var text = await response.Content.ReadAsStringAsync(token);
                parts.Add(text.Length > 120 ? text[..120] : text);
            }

            recorder.Note($"{title}: {string.Join(", ", parts)}");
        }

        var image = $"/Items/{id}/Images/Primary";
        recorder.Note("-- formats");
        await GetAsync("no Accept, the original size", image);
        image += "?maxWidth=100";
        await GetAsync("no Accept", image);
        await GetAsync("Accept image/webp", image, r => r.Headers.TryAddWithoutValidation("Accept", "image/webp"));
        await GetAsync("Accept image/webp with a quality", image, r => r.Headers.TryAddWithoutValidation("Accept", "image/webp;q=0.9, image/png;q=0.5"));
        await GetAsync("Accept image/gif", image, r => r.Headers.TryAddWithoutValidation("Accept", "image/gif"));
        await GetAsync("Accept */*", image, r => r.Headers.TryAddWithoutValidation("Accept", "*/*"));
        await GetAsync("accept=webp parameter", image + "&accept=webp");
        await GetAsync("a Crosswalk Android user agent", image, r => r.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Linux; Android 9) Crosswalk/23"));
        await GetAsync("format=Png beats Accept image/webp", image + "&format=Png", r => r.Headers.TryAddWithoutValidation("Accept", "image/webp"));

        image = $"/Items/{id}/Images/Primary";
        recorder.Note("-- caching");
        await GetAsync("without a tag", image);
        await GetAsync("with the tag", $"{image}?tag={tag}");
        await GetAsync("If-None-Match the quoted tag", $"{image}?tag={tag}", r => r.Headers.TryAddWithoutValidation("If-None-Match", $"\"{tag}\""));
        await GetAsync("If-None-Match the bare tag", $"{image}?tag={tag}", r => r.Headers.TryAddWithoutValidation("If-None-Match", tag));
        await GetAsync("If-None-Match another tag", $"{image}?tag={tag}", r => r.Headers.TryAddWithoutValidation("If-None-Match", "\"other\""));
        await GetAsync("If-Modified-Since in the future", image, r => r.Headers.TryAddWithoutValidation("If-Modified-Since", "Fri, 01 Jan 2100 00:00:00 GMT"));
        await GetAsync("If-Modified-Since long ago", image, r => r.Headers.TryAddWithoutValidation("If-Modified-Since", "Mon, 01 Jan 1990 00:00:00 GMT"));
        await GetAsync("Cache-Control no-cache with the tag", $"{image}?tag={tag}", r => r.Headers.TryAddWithoutValidation("Cache-Control", "no-cache"));

        recorder.Note("-- indicators");
        foreach (var query in new[] { "percentPlayed=0", "percentPlayed=100", "percentPlayed=50&unplayedCount=3", "unplayedCount=0", "unplayedCount=3", "fillWidth=40&fillHeight=60", "fillWidth=40&fillHeight=60&unplayedCount=2&format=Png" })
        {
            await GetAsync(query, $"{image}?{query}");
        }

        recorder.Note("-- images that are not there");
        var routes = new[]
        {
            $"/Items/{id}/Images/Backdrop",
            $"/Items/{id}/Images/Primary/3",
            $"/Items/{Unknown}/Images/Primary",
            $"/Items/{Unknown}/Images/Primary/0/tag/Png/100/100/0/0",
            "/Artists/No Such Artist/Images/Primary/0",
            "/Genres/No Such Genre/Images/Primary",
            "/Genres/Imagery/Images/Primary",
            "/Genres/No Such Genre/Images/Primary/0",
            "/MusicGenres/No Such Genre/Images/Primary",
            "/MusicGenres/No Such Genre/Images/Primary/0",
            "/Persons/No Such Person/Images/Primary",
            "/Persons/No Such Person/Images/Primary/0",
            "/Persons/Imaged Person/Images/Primary",
            "/Studios/No Such Studio/Images/Primary",
            "/Studios/No Such Studio/Images/Primary/0",
            "/Studios/Image Works/Images/Primary",
            "/Years/1850/Images/Primary/0",
            $"/UserImage?userId={Unknown}",
            $"/UserImage?userId={adminId}",
        };
        foreach (var route in routes)
        {
            await GetAsync(route.Replace(id, "{movie}", StringComparison.Ordinal).Replace(adminId, "{admin}", StringComparison.Ordinal), route);
        }

        using (var anonymous = _factory.CreateClient())
        {
            await GetAsync("/UserImage without a user, unauthenticated", "/UserImage", client: anonymous);
        }

        recorder.Note("-- uploads that are refused");
        using (var response = await admin.PostAsync(new Uri($"/Items/{id}/Images/Backdrop", UriKind.Relative), new StringContent(PngBase64, Encoding.UTF8, "text/plain"), token))
        {
            recorder.Note($"item image as text/plain: {(int)response.StatusCode}");
        }

        using (var response = await admin.PostAsync(new Uri($"/UserImage?userId={adminId}", UriKind.Relative), new StringContent(PngBase64, Encoding.UTF8, "text/plain"), token))
        {
            recorder.Note($"profile image as text/plain: {(int)response.StatusCode}");
        }

        string otherId;
        using (var response = await admin.PostAsync(new Uri("/Users/New", UriKind.Relative), new StringContent("""{"Name":"Picture User","Password":"picture-secret"}""", Encoding.UTF8, "application/json"), token))
        {
            otherId = JsonNode.Parse(await response.Content.ReadAsStringAsync(token))!["Id"]!.GetValue<string>();
        }

        var header = "MediaBrowser Client=\"Jellyfin Acceptance\", DeviceId=\"imagedelivery-user\", Device=\"Picture User\", Version=\"10.8.0\"";
        using var other = _factory.CreateClient();
        using (var anonymous = _factory.CreateClient())
        {
            anonymous.DefaultRequestHeaders.Add(AuthHelper.AuthHeaderName, header);
            using var login = await anonymous.PostAsync(new Uri("/Users/AuthenticateByName", UriKind.Relative), new StringContent("""{"Username":"Picture User","Pw":"picture-secret"}""", Encoding.UTF8, "application/json"), token);
            other.DefaultRequestHeaders.Add(AuthHelper.AuthHeaderName, header + $", Token={JsonNode.Parse(await login.Content.ReadAsStringAsync(token))!["AccessToken"]}");
        }

        using (var response = await other.PostAsync(new Uri($"/UserImage?userId={adminId}", UriKind.Relative), new StringContent(PngBase64, Encoding.UTF8, "image/png"), token))
        {
            recorder.Note($"a user setting the administrator's profile image: {(int)response.StatusCode}");
        }

        using (var response = await other.DeleteAsync(new Uri($"/UserImage?userId={adminId}", UriKind.Relative), token))
        {
            recorder.Note($"a user deleting the administrator's profile image: {(int)response.StatusCode}");
        }

        using (var response = await other.PostAsync(new Uri($"/UserImage?userId={otherId}", UriKind.Relative), new StringContent(PngBase64, Encoding.UTF8, "image/png"), token))
        {
            recorder.Note($"a user setting their own profile image: {(int)response.StatusCode}");
        }

        await GetAsync("their profile image", $"/UserImage?userId={otherId}");
        using (var response = await other.DeleteAsync(new Uri($"/UserImage?userId={otherId}", UriKind.Relative), token))
        {
            recorder.Note($"a user deleting their own profile image: {(int)response.StatusCode}");
        }

        await GetAsync("their profile image after deleting it", $"/UserImage?userId={otherId}");

        recorder.Verify(Suite, "flow-image-delivery");
    }
}
