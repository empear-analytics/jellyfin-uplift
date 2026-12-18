using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using BlurHashSharp.SkiaSharp;
using Jellyfin.Extensions;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.Drawing;
using MediaBrowser.Model.Drawing;
using Microsoft.Extensions.Logging;
using SkiaSharp;
using Svg;
using Svg.Skia;

namespace Jellyfin.Drawing.Skia;

public partial class SkiaEncoder
{
    /// <inheritdoc />
    /// <exception cref="ArgumentNullException">The path is null.</exception>
    /// <exception cref="FileNotFoundException">The path is not valid.</exception>
    public string GetImageBlurHash(int xComp, int yComp, string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);

        var extension = Path.GetExtension(path.AsSpan()).TrimStart('.');
        if (!SupportedInputFormats.Contains(extension, StringComparison.OrdinalIgnoreCase)
            || extension.Equals(SvgFormat, StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogDebug("Unable to compute blur hash due to unsupported format: {ImagePath}", path);
            return string.Empty;
        }

        // Use FileStream with FileShare.Read instead of having Skia open the file to allow concurrent read access
        using var fileStream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        // Any larger than 128x128 is too slow and there's no visually discernible difference
        return BlurHashEncoder.Encode(xComp, yComp, fileStream, 128, 128);
    }

    /// <inheritdoc />
    public int CreateTrickplayTile(ImageCollageOptions options, int quality, int imgWidth, int? imgHeight)
    {
        var paths = options.InputPaths;
        var tileWidth = options.Width;
        var tileHeight = options.Height;

        if (paths.Count < 1)
        {
            throw new ArgumentException("InputPaths cannot be empty.");
        }
        else if (paths.Count > tileWidth * tileHeight)
        {
            throw new ArgumentException($"InputPaths contains more images than would fit on {tileWidth}x{tileHeight} grid.");
        }

        // If no height provided, use height of first image.
        if (!imgHeight.HasValue)
        {
            imgHeight = GetFirstImageHeight(paths[0], imgWidth);
        }

        // Make horizontal strips using every provided image.
        using var tileGrid = new SKBitmap(imgWidth * tileWidth, imgHeight.Value * tileHeight);
        using var canvas = new SKCanvas(tileGrid);

        var imgIndex = 0;
        for (var y = 0; y < tileHeight; y++)
        {
            for (var x = 0; x < tileWidth; x++)
            {
                if (imgIndex >= paths.Count)
                {
                    break;
                }

                using var img = Decode(paths[imgIndex++], false, null, out _);

                if (img is null)
                {
                    throw new InvalidDataException("Could not decode image data.");
                }

                ValidateTrickplayImageSize(img, new TrickplaySize(imgWidth, imgHeight));

                canvas.DrawBitmap(img, x * imgWidth, y * imgHeight.Value, DefaultSamplingOptions);
            }
        }

        using var outputStream = new SKFileWStream(options.OutputPath);
        tileGrid.Encode(outputStream, SKEncodedImageFormat.Jpeg, quality);

        return imgHeight.Value;
    }

    private int GetFirstImageHeight(string path, int imgWidth)
    {
        using var firstImg = Decode(path, false, null, out _);

        if (firstImg is null)
        {
            throw new InvalidDataException("Could not decode image data.");
        }

        if (firstImg.Width != imgWidth)
        {
            throw new InvalidOperationException("Image width does not match provided width.");
        }

        return firstImg.Height;
    }

    private static void ValidateTrickplayImageSize(SKBitmap img, TrickplaySize size)
    {
        if (img.Width != size.ImgWidth)
        {
            throw new InvalidOperationException("Image width does not match provided width.");
        }

        if (img.Height != size.ImgHeight)
        {
            throw new InvalidOperationException("Image height does not match first image height.");
        }
    }

    /// <summary>
    /// Return the typeface that contains the glyph for the given character.
    /// </summary>
    /// <param name="c">The text character.</param>
    /// <returns>The typeface contains the character.</returns>
    public static SKTypeface? GetFontForCharacter(string c)
    {
        foreach (var typeface in _typefaces)
        {
            if (typeface is not null && typeface.ContainsGlyphs(c))
            {
                return typeface;
            }
        }

        return null;
    }

    private readonly record struct TrickplaySize(int ImgWidth, int? ImgHeight);
}
