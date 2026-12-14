using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Where the wide cover of a movie library puts its backdrop and its name: a short name, a name too
/// long for the cover, names in Hebrew and Arabic (drawn right to left), names whose characters
/// the default font lacks at the start, in the middle and at the end, and a name with a character
/// no font has. Recorded, from the stored cover: its size, the row where the backdrop ends, the
/// colour of the shaded backdrop, and how many white pixels the name has and the box around them.
/// </summary>
/// <remarks>
/// A class of its own; each library holds one movie with a grey backdrop wider than the cover,
/// so the backdrop does not reach the bottom of the cover. The text is drawn with the fonts of the
/// machine, so the boxes are recorded per operating system.
/// </remarks>
public sealed class CoverTextAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "CoverText";

    private const string Dynamic = "Dynamic Image Provider";

    private static readonly (string Folder, string Name)[] _libraries =
    [
        ("short", "Plain"),
        ("long", "A Library Name Far Too Long To Fit On One Cover At The Usual Size"),
        ("hebrew", "סרטים"),
        ("arabic", "أفلام"),
        ("mixedrtl", "סרטים Films"),
        ("start", "映画"),
        ("middle", "Films 映画 Kino"),
        ("end", "Kino 😀"),
        ("nofont", "Odd \u1200 Name")
    ];

    private readonly AcceptanceApplicationFactory _factory;

    public CoverTextAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task CoverText_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "cover-text-" + Path.GetFileName(_factory.Root));

        static byte[] Png(int width, int height, SKColor color)
        {
            using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque));
            bitmap.Erase(color);
            using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            return data.ToArray();
        }

        foreach (var (folder, _) in _libraries)
        {
            var movie = $"{folder}/Cover Text {folder} (2001)";
            OfflineLibraries.Write(root, $"{movie}/Cover Text {folder} (2001).mkv");
            OfflineLibraries.Write(root, $"{movie}/poster.png", Png(200, 300, new SKColor(128, 128, 128)));
            OfflineLibraries.Write(root, $"{movie}/backdrop.png", Png(320, 120, new SKColor(128, 128, 128)));
        }

        OfflineLibraries.DisableRemoteFetchers(_factory, Dynamic);
        foreach (var (folder, name) in _libraries)
        {
            await OfflineLibraries.AddAsync(_factory, client, name, "movies", Path.Combine(root, folder), imageFetchers: [Dynamic]);
        }

        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var views = JsonNode.Parse(await client.GetStringAsync("/Library/VirtualFolders", token))!.AsArray();
        var targets = _libraries
            .Select(l => (l.Folder, l.Name, Id: views.FirstOrDefault(v => v!["Locations"]!.AsArray().Any(p => p!.GetValue<string>().EndsWith(Path.DirectorySeparatorChar + l.Folder, StringComparison.Ordinal)))?["ItemId"]?.GetValue<string>()))
            .ToList();

        await _factory.WhileRefreshingAsync(async () =>
        {
            foreach (var (_, _, id) in targets)
            {
                if (id is not null)
                {
                    using (await client.PostAsync(new Uri($"/Items/{id}/Refresh?metadataRefreshMode=Default&imageRefreshMode=FullRefresh&replaceAllImages=true", UriKind.Relative), null, token))
                    {
                    }
                }
            }
        });

        var libraryManager = _factory.Services.GetRequiredService<ILibraryManager>();
        foreach (var (folder, name, id) in targets)
        {
            var path = id is null ? null : libraryManager.GetItemById(Guid.Parse(id))?.GetImagePath(ImageType.Primary, 0);
            recorder.Note($"{folder}: {Describe(path)}");
        }

        recorder.Verify(Suite, "flow-cover-text");
    }

    private static string Describe(string? path)
    {
        if (path is null || !File.Exists(path))
        {
            return "no cover";
        }

        using var bitmap = SKBitmap.Decode(path);
        if (bitmap is null)
        {
            return "a cover that does not decode";
        }

        var pixels = bitmap.Pixels;
        int width = bitmap.Width, height = bitmap.Height;
        SKColor At(int x, int y) => pixels[(y * width) + x];

        var backdropEnds = Enumerable.Range(0, height).FirstOrDefault(y => At(4, y) == SKColors.Black, -1);
        var shade = At(4, 4);

        int count = 0, left = width, right = -1, top = height, bottom = -1;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var c = At(x, y);
                if (c.Red > 200 && c.Green > 200 && c.Blue > 200)
                {
                    count++;
                    left = Math.Min(left, x);
                    right = Math.Max(right, x);
                    top = Math.Min(top, y);
                    bottom = Math.Max(bottom, y);
                }
            }
        }

        var text = count == 0 ? "no white text" : $"{count} white pixels in x {left}-{right}, y {top}-{bottom}";
        return string.Create(CultureInfo.InvariantCulture, $"{width}x{height}, backdrop ends at row {backdropEnds}, shade #{shade.Red:X2}{shade.Green:X2}{shade.Blue:X2}, {text}");
    }
}
