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
    private SKBitmap? GetBitmapFromSvg(string path)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("File not found", path);
        }

        if (!SvgSecurityValidator.IsSafe(path, out var reason))
        {
            _logger.LogError("Refusing to render SVG {FilePath}: {Reason}", path, reason);
            return null;
        }

        using var svg = SKSvg.CreateFromFile(path);
        if (svg.Drawable is null)
        {
            return null;
        }

        var width = (int)Math.Round(svg.Drawable.Bounds.Width);
        var height = (int)Math.Round(svg.Drawable.Bounds.Height);

        SKBitmap? bitmap = null;
        try
        {
            bitmap = new SKBitmap(width, height);
            using var canvas = new SKCanvas(bitmap);
            canvas.DrawPicture(svg.Picture);
            canvas.Flush();
            canvas.Save();

            return bitmap!;
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Detected intermediary error extracting image {0}", path);
            bitmap?.Dispose();
            throw;
        }
    }

    private SKBitmap OrientImage(SKBitmap bitmap, SKEncodedOrigin origin)
    {
        var needsFlip = origin is SKEncodedOrigin.LeftBottom or SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.RightTop;
        SKBitmap? rotated = null;
        try
        {
            rotated = needsFlip
                ? new SKBitmap(bitmap.Height, bitmap.Width)
                : new SKBitmap(bitmap.Width, bitmap.Height);
            using var surface = new SKCanvas(rotated);
            ApplyOriginTransform(surface, rotated, origin);

            surface.DrawBitmap(bitmap, 0, 0, DefaultSamplingOptions);
            return rotated;
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Detected intermediary error rotating image");
            rotated?.Dispose();
            throw;
        }
    }

    private static void ApplyOriginTransform(SKCanvas surface, SKBitmap rotated, SKEncodedOrigin origin)
    {
        var midX = (float)rotated.Width / 2;
        var midY = (float)rotated.Height / 2;

        switch (origin)
        {
            case SKEncodedOrigin.TopRight:
                surface.Scale(-1, 1, midX, midY);
                break;
            case SKEncodedOrigin.BottomRight:
                surface.RotateDegrees(180, midX, midY);
                break;
            case SKEncodedOrigin.BottomLeft:
                surface.Scale(1, -1, midX, midY);
                break;
            case SKEncodedOrigin.LeftTop:
                surface.Translate(0, -rotated.Height);
                surface.Scale(1, -1, midX, midY);
                surface.RotateDegrees(-90);
                break;
            case SKEncodedOrigin.RightTop:
                surface.Translate(rotated.Width, 0);
                surface.RotateDegrees(90);
                break;
            case SKEncodedOrigin.RightBottom:
                surface.Translate(rotated.Width, 0);
                surface.Scale(1, -1, midX, midY);
                surface.RotateDegrees(90);
                break;
            case SKEncodedOrigin.LeftBottom:
                surface.Translate(0, rotated.Height);
                surface.RotateDegrees(-90);
                break;
        }
    }
}
