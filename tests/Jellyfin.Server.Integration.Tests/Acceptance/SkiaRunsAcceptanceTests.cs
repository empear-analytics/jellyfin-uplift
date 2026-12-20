using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Jellyfin.Drawing.Skia;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Drawing;
using MediaBrowser.Model.Drawing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SkiaSharp;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// How the Skia image encoder reads, measures and draws images, by the pixels it writes: the size
/// of a missing file, a safe, an unsafe and a broken SVG, an empty file, a PNG, a file that is no
/// image, and PNGs with an accented and with a Japanese name; blur hashes of a PNG, an SVG and a
/// text file; encoding a text file, a PNG into SVG, a PNG with default options with and without
/// auto-orientation, a downscale and a width larger than the image, a background colour behind a half-transparent
/// PNG, a foreground layer with an opacity under the invariant and the Swedish culture and with no number, a blur, an unplayed count, a played
/// percentage, a grey JPEG, a GIF of one frame and one of two, an image that is not one, and a safe
/// and an unsafe SVG; and trickplay tiles from no images, too many images, images of the wrong
/// width or height, an image that is not one, and three images on a two by two grid with and
/// without a given height. Recorded: per step, what came back or was thrown, the size, colour type
/// and some pixels of the written image, the encoder's log lines, and the temporary copies it
/// leaves behind.
/// </summary>
/// <remarks>
/// The encoder is made in process with a logger of its own and application paths whose temporary
/// folder is a folder of this suite.
/// </remarks>
public sealed class SkiaRunsAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "SkiaRuns";

    private readonly AcceptanceApplicationFactory _factory;

    public SkiaRunsAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task SkiaRuns_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var root = Path.Combine(_factory.Root, "skia-runs");
        var temp = Path.Combine(root, "temp");
        var input = Path.Combine(root, "input");
        var output = Path.Combine(root, "output");
        Directory.CreateDirectory(temp);
        Directory.CreateDirectory(input);
        var logger = new CollectingLogger();
        var encoder = new SkiaEncoder(logger, PathsProxy.Create(_factory.Services.GetRequiredService<IApplicationPaths>(), temp));

        string In(string name) => Path.Combine(input, name);
        string Out(string name) => Path.Combine(output, name);

        WriteInputs(input);

        recorder.Note("== sizes");
        foreach (var name in new[] { "missing.png", "safe.svg", "unsafe.svg", "broken.svg", "empty.png", "pattern.png", "not-an-image.png", "bild-ö.png", "画像.png", "grey.jpg", "two-frames.gif" })
        {
            Step($"size of {name}", () =>
            {
                var size = encoder.GetImageSize(In(name));
                return $"{size.Width}x{size.Height}";
            });
        }

        recorder.Note("== blur hashes");
        foreach (var name in new[] { "pattern.png", "safe.svg", "notes.txt", "bild-ö.png" })
        {
            Step($"blur hash of {name}", () => $"\"{encoder.GetImageBlurHash(4, 3, In(name))}\"");
        }

        Step("blur hash of no path", () => encoder.GetImageBlurHash(4, 3, string.Empty));

        recorder.Note("== encoding");
        Encode("a text file", "notes.txt", new(), ImageFormat.Png);
        Encode("a PNG into SVG", "pattern.png", new(), ImageFormat.Svg);
        Encode("a PNG with default options", "pattern.png", new(), ImageFormat.Png);
        Encode("a PNG with default options, auto-oriented", "pattern.png", new(), ImageFormat.Png, autoOrient: true);
        Encode("a downscale to 20 wide", "pattern.png", new() { MaxWidth = 20 }, ImageFormat.Png);
        Encode("a width of 80, more than the image has", "pattern.png", new() { Width = 80 }, ImageFormat.Png);
        Encode("quality 50 into JPEG", "pattern.png", new() { Quality = 50 }, ImageFormat.Jpg);
        Encode("a green background behind a half-transparent PNG", "half-transparent.png", new() { BackgroundColor = "00ff00" }, ImageFormat.Png);
        Encode("a foreground layer of 0.25, invariant culture", "pattern.png", new() { ForegroundLayer = "0.25" }, ImageFormat.Png, culture: CultureInfo.InvariantCulture);
        Encode("a foreground layer of 0.25, Swedish culture", "pattern.png", new() { ForegroundLayer = "0.25" }, ImageFormat.Png, culture: CultureInfo.GetCultureInfo("sv-SE"));
        Encode("a foreground layer of 0,25, Swedish culture", "pattern.png", new() { ForegroundLayer = "0,25" }, ImageFormat.Png, culture: CultureInfo.GetCultureInfo("sv-SE"));
        Encode("a foreground layer that is no number", "pattern.png", new() { ForegroundLayer = "dark" }, ImageFormat.Png);
        Encode("a blur of 4", "pattern.png", new() { Blur = 4 }, ImageFormat.Png);
        Encode("a blur of 0", "pattern.png", new() { Blur = 0, MaxWidth = 20 }, ImageFormat.Png);
        Encode("an unplayed count of 3", "pattern.png", new() { UnplayedCount = 3, Width = 200 }, ImageFormat.Png);
        Encode("50 percent played", "pattern.png", new() { PercentPlayed = 50, Width = 200 }, ImageFormat.Png);
        using (var grey = SKBitmap.Decode(In("grey.jpg")))
        {
            recorder.Note($"grey.jpg decodes as {grey.ColorType}");
        }

        Encode("a grey JPEG, resized", "grey.jpg", new() { MaxWidth = 20 }, ImageFormat.Png);
        Encode("a GIF of one frame", "one-frame.gif", new() { Width = 4 }, ImageFormat.Png);
        Encode("a GIF of two frames", "two-frames.gif", new() { Width = 4 }, ImageFormat.Png);
        Encode("a JPEG that is no image", "not-an-image.jpg", new() { MaxWidth = 20 }, ImageFormat.Png);
        Encode("a PNG with a Japanese name", "画像.png", new() { MaxWidth = 8 }, ImageFormat.Png);
        Encode("a safe SVG", "safe.svg", new() { Width = 60 }, ImageFormat.Png);
        Encode("an unsafe SVG", "unsafe.svg", new() { Width = 60 }, ImageFormat.Png);

        recorder.Note("== trickplay tiles");
        Tile("no images", [], 2, 2, 20, null);
        Tile("five images on a 2x2 grid", ["tile-red.png", "tile-green.png", "tile-blue.png", "tile-red.png", "tile-green.png"], 2, 2, 20, null);
        Tile("a first image of the wrong width", ["tile-wide.png", "tile-red.png"], 2, 2, 20, null);
        Tile("a later image of the wrong width", ["tile-red.png", "tile-wide.png"], 2, 2, 20, 10);
        Tile("a later image of the wrong height", ["tile-red.png", "tile-tall.png"], 2, 2, 20, 10);
        Tile("a first image that is no image", ["not-an-image.jpg"], 2, 2, 20, null);
        Tile("a later image that is no image", ["tile-red.png", "not-an-image.jpg"], 2, 2, 20, 10);
        Tile("three images on a 2x2 grid", ["tile-red.png", "tile-green.png", "tile-blue.png"], 2, 2, 20, null);
        Tile("three images on a 3x1 grid, height given", ["tile-red.png", "tile-green.png", "tile-blue.png"], 3, 1, 20, 10);

        recorder.Verify(Suite, "flow-skia-runs");

        void Encode(string step, string name, ImageProcessingOptions options, ImageFormat format, bool autoOrient = false, CultureInfo? culture = null)
        {
            options.SupportedOutputFormats = [ImageFormat.Png, ImageFormat.Jpg];
            if (options.Quality == 0)
            {
                options.Quality = 90;
            }

            var target = Out(step.Replace(' ', '-') + "." + format.ToString().ToLowerInvariant());
            Step(step, () =>
            {
                var previous = CultureInfo.CurrentCulture;
                CultureInfo.CurrentCulture = culture ?? CultureInfo.InvariantCulture;
                string result;
                try
                {
                    result = encoder.EncodeImage(In(name), DateTime.UnixEpoch, target, autoOrient, null, options.Quality, options, format);
                }
                finally
                {
                    CultureInfo.CurrentCulture = previous;
                }

                return result == In(name) ? "returned the input" : result == target ? "wrote " + Describe(target) : "returned " + result;
            });
        }

        void Tile(string step, string[] names, int width, int height, int imageWidth, int? imageHeight)
        {
            var target = Out("tile-" + step.Replace(' ', '-') + ".jpg");
            Directory.CreateDirectory(output);
            Step($"tile: {step}", () =>
            {
                var options = new ImageCollageOptions { InputPaths = names.Select(In).ToArray(), OutputPath = target, Width = width, Height = height };
                var returned = encoder.CreateTrickplayTile(options, 90, imageWidth, imageHeight);
                using var tile = SKBitmap.Decode(target);
                var cells = new List<string>();
                for (var y = 0; y < height; y++)
                {
                    for (var x = 0; x < width; x++)
                    {
                        cells.Add(Name(tile.GetPixel((x * imageWidth) + (imageWidth / 2), (y * returned) + (returned / 2))));
                    }
                }

                return $"returned height {returned}, wrote {tile.Width}x{tile.Height}, cells {string.Join(' ', cells)}";
            });
        }

        void Step(string step, Func<string> run)
        {
            recorder.Note($"-- {step}");
            logger.Clear();
            try
            {
                recorder.Note("  " + run());
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or InvalidDataException or FileNotFoundException or IOException)
            {
                recorder.Note($"  threw {ex.GetType().Name}: {Show(ex.Message)}");
            }

            foreach (var line in logger.Lines)
            {
                recorder.Note("  log " + Show(line));
            }

            var left = Directory.GetFiles(temp).Select(Path.GetFileName).ToList();
            if (left.Count > 0)
            {
                recorder.Note($"  left in the temp folder: {left.Count} files starting {string.Join(", ", left.Select(f => f![..5]).Distinct())}");
                foreach (var file in Directory.GetFiles(temp))
                {
                    File.Delete(file);
                }
            }
        }

        string Show(string line) => _factory.Mask(line.Replace(input + Path.DirectorySeparatorChar, "<input>/", StringComparison.Ordinal));
    }

    private static void WriteInputs(string input)
    {
        Png(Path.Combine(input, "pattern.png"), 40, 30, (x, y) => x < 20 ? (y < 15 ? SKColors.Red : SKColors.Blue) : ((x + y) % 2 == 0 ? SKColors.White : SKColors.Black));
        Png(Path.Combine(input, "half-transparent.png"), 40, 30, (x, _) => x < 20 ? SKColors.Transparent : SKColors.Red);
        Png(Path.Combine(input, "bild-ö.png"), 24, 16, (_, _) => SKColors.Green);
        Png(Path.Combine(input, "画像.png"), 16, 24, (_, _) => SKColors.Blue);
        Gray(Path.Combine(input, "grey.jpg"), 40, 30, new SKColor(128, 128, 128));
        File.WriteAllBytes(Path.Combine(input, "one-frame.gif"), Gif(1));
        File.WriteAllBytes(Path.Combine(input, "two-frames.gif"), Gif(2));
        File.WriteAllBytes(Path.Combine(input, "empty.png"), []);
        File.WriteAllText(Path.Combine(input, "not-an-image.png"), "this is no image");
        File.WriteAllText(Path.Combine(input, "not-an-image.jpg"), "this is no image");
        File.WriteAllText(Path.Combine(input, "notes.txt"), "text");
        File.WriteAllText(Path.Combine(input, "safe.svg"), "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"30\" height=\"20\"><rect width=\"30\" height=\"20\" fill=\"#ff0000\"/></svg>");
        File.WriteAllText(Path.Combine(input, "unsafe.svg"), "<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:xlink=\"http://www.w3.org/1999/xlink\" width=\"30\" height=\"20\"><image href=\"http://127.0.0.1:9/x.png\" width=\"30\" height=\"20\"/></svg>");
        File.WriteAllText(Path.Combine(input, "broken.svg"), "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"30\"");
        foreach (var (name, color) in new[] { ("red", SKColors.Red), ("green", SKColors.Lime), ("blue", SKColors.Blue) })
        {
            Png(Path.Combine(input, $"tile-{name}.png"), 20, 10, (_, _) => color);
        }

        Png(Path.Combine(input, "tile-wide.png"), 24, 10, (_, _) => SKColors.Red);
        Png(Path.Combine(input, "tile-tall.png"), 20, 12, (_, _) => SKColors.Red);
    }

    private static string Describe(string path)
    {
        using var bitmap = SKBitmap.Decode(path);
        var points = new[] { (0, 0), (bitmap.Width / 4, bitmap.Height / 4), (bitmap.Width / 2, bitmap.Height / 2), ((bitmap.Width * 3) / 4, (bitmap.Height * 3) / 4), (bitmap.Width - 1, bitmap.Height - 1) };
        var pixels = string.Join(' ', points.Select(p => Hex(bitmap.GetPixel(p.Item1, p.Item2))));
        var hash = Convert.ToHexString(SHA256.HashData(bitmap.Bytes))[..12];

        // Skia decodes into the platform's pixel format (RGBA on macOS, BGRA on Windows); the
        // pixels above are read through it, the hash of the raw bytes is per platform.
        return $"{Path.GetExtension(path)} {bitmap.Width}x{bitmap.Height}, pixels {pixels}, hash {hash}";
    }

    private static string Hex(SKColor c) => $"{c.Red:x2}{c.Green:x2}{c.Blue:x2}{c.Alpha:x2}";

    private static string Name(SKColor c)
        => (c.Red > 160, c.Green > 160, c.Blue > 160) switch
        {
            (true, false, false) => "red",
            (false, true, false) => "green",
            (false, false, true) => "blue",
            (false, false, false) => "black",
            (true, true, true) => "white",
            _ => Hex(c),
        };

    private static void Png(string path, int width, int height, Func<int, int, SKColor> color)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                bitmap.SetPixel(x, y, color(x, y));
            }
        }

        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(path, data.ToArray());
    }

    private static void Gray(string path, int width, int height, SKColor color)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Gray8, SKAlphaType.Opaque));
        bitmap.Erase(color);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, 100);
        File.WriteAllBytes(path, data.ToArray());
    }

    // A GIF of 1x1 pixels with the given number of frames: a red one, then a blue one.
    private static byte[] Gif(int frames)
    {
        var bytes = new List<byte>();
        bytes.AddRange("GIF89a"u8.ToArray());
        bytes.AddRange([1, 0, 1, 0, 0x80, 0, 0, 0xFF, 0, 0, 0, 0, 0xFF]);
        if (frames > 1)
        {
            bytes.AddRange([0x21, 0xFF, 0x0B, .. "NETSCAPE2.0"u8.ToArray(), 3, 1, 0, 0, 0]);
        }

        for (var i = 0; i < frames; i++)
        {
            bytes.AddRange([0x21, 0xF9, 4, 0, 10, 0, 0, 0]);
            bytes.AddRange([0x2C, 0, 0, 0, 0, 1, 0, 1, 0, 0]);
            bytes.AddRange(i == 0 ? [2, 2, 0x44, 1, 0] : [2, 2, 0x4C, 1, 0]);
        }

        bytes.Add(0x3B);
        return [.. bytes];
    }

    private sealed class CollectingLogger : ILogger<SkiaEncoder>
    {
        private ConcurrentQueue<string> _lines = new();

        public IEnumerable<string> Lines => _lines;

        public void Clear() => _lines = new();

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
            => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => _lines.Enqueue($"{logLevel}: {formatter(state, exception)}{(exception is null ? string.Empty : $" ({exception.GetType().Name})")}");
    }

#pragma warning disable CA1034 // Nested types should not be visible: the proxy belongs to this suite alone.
    /// <summary>
    /// Application paths that answer the temporary folder with a folder of their own, and pass
    /// everything else on.
    /// </summary>
    public class PathsProxy : DispatchProxy
    {
        private IApplicationPaths? _inner;
        private string? _temp;

        internal static IApplicationPaths Create(IApplicationPaths inner, string temp)
        {
            var proxy = DispatchProxy.Create<IApplicationPaths, PathsProxy>();
            var self = (PathsProxy)(object)proxy;
            self._inner = inner;
            self._temp = temp;
            return proxy;
        }

        /// <inheritdoc />
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
            => targetMethod?.Name == "get_TempDirectory" ? _temp : targetMethod?.Invoke(_inner, args);
    }
#pragma warning restore CA1034
}
