using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using MediaBrowser.Controller;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// The splash screen a library scan draws from the posters and backdrops of its movies: first from
/// posters and backdrops of one shape, beside a movie whose pictures do not decode and a movie
/// rated R; then with thumbs, which are taken before backdrops; then with posters that no longer
/// decode. Recorded: the size of the picture, which colours it shows, and, while every picture
/// has the same shape, where it is lit along a few lines across it.
/// </summary>
/// <remarks>
/// A class of its own, so that the splash screen is drawn from this suite's movies only. The wall
/// starts each row with a poster or a backdrop at random, and posters and backdrops come in a
/// random order; with every picture of one shape the layout is the same each time and only the
/// colours move, so the lit pixels are recorded without their colour. Once the thumbs have another
/// shape, only the colours seen are recorded.
/// </remarks>
public sealed class SplashscreenWallAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "SplashscreenWall";

    private readonly AcceptanceApplicationFactory _factory;

    public SplashscreenWallAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task SplashscreenWall_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "splashscreen-wall-" + Path.GetFileName(_factory.Root));
        var splash = Path.Combine(_factory.Services.GetRequiredService<IServerApplicationPaths>().DataPath, "splashscreen.png");

        static byte[] Picture(SKColor color, int width, int height)
        {
            using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque));
            bitmap.Erase(color);
            using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            return data.ToArray();
        }

        var plain = new[] { "One (2001)", "Two (2002)", "Three (2003)", "Four (2004)" };
        foreach (var name in plain)
        {
            OfflineLibraries.Write(root, $"movies/{name}/{name}.mkv");
            OfflineLibraries.Write(root, $"movies/{name}/poster.png", Picture(SKColors.Red, 200, 300));
            OfflineLibraries.Write(root, $"movies/{name}/backdrop.png", Picture(SKColors.Lime, 200, 300));
        }

        OfflineLibraries.Write(root, "movies/Broken (2005)/Broken (2005).mkv");
        OfflineLibraries.Write(root, "movies/Broken (2005)/poster.jpg", "this is no picture at all");
        OfflineLibraries.Write(root, "movies/Broken (2005)/backdrop.jpg", "this is no picture either");
        OfflineLibraries.Write(root, "movies/Rated (2006)/Rated (2006).mkv");
        OfflineLibraries.Write(root, "movies/Rated (2006)/Rated (2006).nfo", "<?xml version=\"1.0\" encoding=\"utf-8\"?><movie><title>Rated</title><mpaa>R</mpaa></movie>");
        OfflineLibraries.Write(root, "movies/Rated (2006)/poster.png", Picture(SKColors.Yellow, 200, 300));
        OfflineLibraries.Write(root, "movies/Rated (2006)/backdrop.png", Picture(SKColors.Yellow, 200, 300));

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Splash Movies", "movies", Path.Combine(root, "movies"));
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var movies = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie&fields=Path,OfficialRating", token))!["Items"]!.AsArray()
            .Where(i => i!["Path"]!.GetValue<string>().StartsWith(root, StringComparison.Ordinal))
            .OrderBy(i => i!["Name"]!.GetValue<string>(), StringComparer.Ordinal)
            .ToList();
        foreach (var movie in movies)
        {
            var images = movie!["ImageTags"]?.AsObject().Select(p => p.Key) ?? [];
            var backdrops = movie["BackdropImageTags"]?.AsArray().Count ?? 0;
            recorder.Note($"{movie["Name"]}: rating {movie["OfficialRating"]?.GetValue<string>() ?? "-"}, images [{string.Join(", ", images.Order(StringComparer.Ordinal))}], backdrops {backdrops}");
        }

        recorder.Note("-- posters and backdrops of one shape");
        var first = Describe(splash, true);
        recorder.Note(first.Text);
        await NoteServedAsync();

        // Thumbs, wider than the posters, for the four plain movies.
        foreach (var name in plain)
        {
            OfflineLibraries.Write(root, $"movies/{name}/thumb.png", Picture(SKColors.Blue, 300, 200));
        }

        await RefreshAllAsync();
        await _factory.ScanLibraryAsync();
        recorder.Note("-- with thumbs");
        var second = Describe(splash, false);
        recorder.Note(second.Text);
        recorder.Note($"drawn again: {(second.Bytes.SequenceEqual(first.Bytes) ? "no" : "yes")}");

        // Every poster stops decoding; the paths stay listed.
        foreach (var name in plain)
        {
            OfflineLibraries.Write(root, $"movies/{name}/poster.png", "no longer a picture");
        }

        OfflineLibraries.Write(root, "movies/Rated (2006)/poster.png", "no longer a picture");
        await _factory.ScanLibraryAsync();
        recorder.Note("-- with posters that do not decode");
        var third = Describe(splash, false);
        recorder.Note($"drawn again: {(third.Bytes.SequenceEqual(second.Bytes) ? "no" : "yes")}");

        recorder.Verify(Suite, "flow-splashscreen-wall");

        async Task RefreshAllAsync()
        {
            await _factory.WhileRefreshingAsync(async () =>
            {
                foreach (var movie in movies)
                {
                    using var response = await client.PostAsync(new Uri($"/Items/{movie!["Id"]}/Refresh?metadataRefreshMode=Default&imageRefreshMode=FullRefresh", UriKind.Relative), null, token);
                    response.EnsureSuccessStatusCode();
                }
            });
        }

        async Task NoteServedAsync()
        {
            using var response = await client.GetAsync(new Uri("/Branding/Splashscreen?format=Png", UriKind.Relative), token);
            var bytes = await response.Content.ReadAsByteArrayAsync(token);
            using var codec = response.IsSuccessStatusCode ? SKCodec.Create(new SKMemoryStream(bytes)) : null;
            recorder.Note($"served: {(int)response.StatusCode} {response.Content.Headers.ContentType?.MediaType}{(codec is null ? string.Empty : $", {codec.Info.Width}x{codec.Info.Height} {codec.EncodedFormat}")}");
        }
    }

    private static (string Text, byte[] Bytes) Describe(string path, bool layout)
    {
        if (!File.Exists(path))
        {
            return ("splash screen: none", []);
        }

        var bytes = File.ReadAllBytes(path);
        using var bitmap = SKBitmap.Decode(bytes);
        if (bitmap is null)
        {
            return ($"splash screen: {bytes.Length} bytes that do not decode", bytes);
        }

        var pixels = bitmap.Pixels;
        int width = bitmap.Width, height = bitmap.Height;
        bool Lit(int x, int y)
        {
            var c = pixels[(y * width) + x];
            return Math.Max(c.Red, Math.Max(c.Green, c.Blue)) > 127;
        }

        bool Shows(Func<SKColor, bool> test) => pixels.Any(test);
        var colours = new[]
        {
            ("red", Shows(c => c.Red > 200 && c.Green < 60 && c.Blue < 60)),
            ("green", Shows(c => c.Green > 200 && c.Red < 60 && c.Blue < 60)),
            ("blue", Shows(c => c.Blue > 200 && c.Red < 60 && c.Green < 60)),
            ("yellow", Shows(c => c.Red > 200 && c.Green > 200 && c.Blue < 60))
        };
        var text = $"splash screen: {width}x{height}, shows [{string.Join(", ", colours.Where(c => c.Item2).Select(c => c.Item1))}]";
        if (!layout)
        {
            return (text, bytes);
        }

        var lit = 0;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                lit += Lit(x, y) ? 1 : 0;
            }
        }

        string Line(string name, int length, Func<int, bool> at)
        {
            var runs = 0;
            int firstLit = -1, lastLit = -1;
            for (var i = 0; i < length; i++)
            {
                if (!at(i))
                {
                    continue;
                }

                runs += i == 0 || !at(i - 1) ? 1 : 0;
                firstLit = firstLit < 0 ? i : firstLit;
                lastLit = i;
            }

            return string.Create(CultureInfo.InvariantCulture, $"\n  {name}: {runs} lit runs, from {firstLit} to {lastLit}");
        }

        text += string.Create(CultureInfo.InvariantCulture, $"\nlit pixels: {lit}");
        foreach (var y in new[] { 200, 540, 880 })
        {
            text += Line($"row {y}", width, x => Lit(x, y));
        }

        foreach (var x in new[] { 480, 960, 1440 })
        {
            text += Line($"column {x}", height, y => Lit(x, y));
        }

        return (text, bytes);
    }
}
