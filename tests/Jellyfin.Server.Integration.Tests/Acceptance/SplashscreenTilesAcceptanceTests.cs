using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Jellyfin.Drawing.Skia;
using MediaBrowser.Controller.Drawing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SkiaSharp;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// How the splash screen wall takes its tiles, built in process from pictures made for the test:
/// red posters and blue backdrops of the tile's height, where the wall must take three posters for
/// every two backdrops along each row; one checkered picture smaller than a tile and one larger,
/// used as posters and backdrops alike, so that every tile is the same and the wall comes out the
/// same on every run; and posters without any backdrop that can be read. Recorded: the share of
/// the coloured pixels that is poster red (and whether it lies near three in five), a hash of the
/// pixels of each checkered wall, and for the last case the exception, the log lines and whether a
/// file was written.
/// </summary>
/// <remarks>
/// The wall starts each row at a random place in its poster and backdrop order, so the first case
/// records the share as a range. The hashes depend on Skia's resampling: they are pinned per
/// operating system.
/// </remarks>
public sealed class SplashscreenTilesAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "SplashscreenTiles";

    // The wall's tiles are a sixth of its height of 2160 pixels.
    private const int TileHeight = 360;

    private readonly AcceptanceApplicationFactory _factory;

    public SplashscreenTilesAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task SplashscreenTiles_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "splash-tiles-" + Path.GetFileName(_factory.Root));
        Directory.CreateDirectory(root);
        var encoder = (SkiaEncoder)_factory.Services.GetRequiredService<IImageEncoder>();

        var red = Picture(root, "red.png", 240, TileHeight, (_, _) => SKColors.Red);
        var blue = Picture(root, "blue.png", 240, TileHeight, (_, _) => SKColors.Blue);
        var small = Picture(root, "small.png", 40, 60, Checkered(5));
        var large = Picture(root, "large.png", 400, 600, Checkered(7));

        recorder.Note("== red posters, blue backdrops");
        var output = Path.Combine(root, "posters-and-backdrops.png");
        recorder.Note(Build([red], [blue], output));
        var (posters, backdrops) = Count(output);
        var share = (double)posters / (posters + backdrops);
        recorder.Note($"poster red in the coloured pixels: {(share > 0.55 && share < 0.65 ? "between 55% and 65%, near three in five" : share.ToString("P0", CultureInfo.InvariantCulture))}");

        foreach (var (name, path) in new[] { ("a picture smaller than a tile (40x60)", small), ("a picture larger than a tile (400x600)", large) })
        {
            recorder.Note($"== {name} as every poster and backdrop");
            output = Path.Combine(root, Path.GetFileNameWithoutExtension(path) + "-wall.png");
            recorder.Note(Build([path], [path], output));
            recorder.Note($"wall pixel hash: {Hash(output)}");
        }

        recorder.Note("== posters, and a backdrop that is not there");
        output = Path.Combine(root, "no-backdrop.png");
        recorder.Note(Build([red], [Path.Combine(root, "missing.png")], output));

        recorder.Verify(Suite, "flow-splashscreen-tiles");

        string Build(IReadOnlyList<string> posterPaths, IReadOnlyList<string> backdropPaths, string path)
        {
            var logger = new CollectingLogger();
            var builder = new SplashscreenBuilder(encoder, logger);
            string outcome;
            try
            {
                builder.GenerateSplash(posterPaths, backdropPaths, path);
                outcome = "built";
            }
            catch (Exception ex)
            {
                outcome = $"threw {ex.GetType().Name}: {ex.Message}";
            }

            var lines = logger.Lines.Select(l => "\n  log " + l);
            return $"{outcome}; file written: {File.Exists(path)}{string.Concat(lines)}";
        }
    }

    private static Func<int, int, SKColor> Checkered(int size)
        => (x, y) => ((x / size) + (y / size)) % 2 == 0 ? SKColors.White : new SKColor(30, 90, 200);

    private static string Picture(string folder, string name, int width, int height, Func<int, int, SKColor> color)
    {
        using var bitmap = new SKBitmap(width, height);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                bitmap.SetPixel(x, y, color(x, y));
            }
        }

        var path = Path.Combine(folder, name);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(path, data.ToArray());
        return path;
    }

    private static (int Red, int Blue) Count(string path)
    {
        using var bitmap = SKBitmap.Decode(path);
        int red = 0, blue = 0;
        foreach (var pixel in bitmap.Pixels)
        {
            if (pixel.Red > 150 && pixel.Green < 80 && pixel.Blue < 80)
            {
                red++;
            }
            else if (pixel.Blue > 150 && pixel.Red < 80 && pixel.Green < 80)
            {
                blue++;
            }
        }

        return (red, blue);
    }

    private static string Hash(string path)
    {
        using var bitmap = SKBitmap.Decode(path);
        return Convert.ToHexString(SHA256.HashData(bitmap.Bytes))[..16];
    }

    private sealed class CollectingLogger : ILogger
    {
        private readonly ConcurrentQueue<string> _lines = new();

        public IEnumerable<string> Lines => _lines;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
            => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => _lines.Enqueue($"{logLevel}: {formatter(state, exception)}{(exception is null ? string.Empty : $" ({exception.GetType().Name})")}");
    }
}
