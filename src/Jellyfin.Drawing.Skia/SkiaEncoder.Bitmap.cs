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
    /// <summary>
    /// Decode an image.
    /// </summary>
    /// <param name="path">The filepath of the image to decode.</param>
    /// <param name="forceCleanBitmap">Whether to force clean the bitmap.</param>
    /// <param name="orientation">The orientation of the image.</param>
    /// <param name="origin">The detected origin of the image.</param>
    /// <returns>The resulting bitmap of the image.</returns>
    internal SKBitmap? Decode(string path, bool forceCleanBitmap, ImageOrientation? orientation, out SKEncodedOrigin origin)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("File not found", path);
        }

        var requiresTransparencyHack = _transparentImageTypes.Contains(Path.GetExtension(path));

        if (RequiresCleanDecode(new CleanDecodeFlags(requiresTransparencyHack, forceCleanBitmap)))
        {
            using SKCodec codec = SKCodec.Create(NormalizePath(path), out SKCodecResult res);
            if (res != SKCodecResult.Success)
            {
                origin = GetSKEncodedOrigin(orientation);
                return null;
            }

            ThrowIfMultiFrame(codec);

            // create the bitmap
            SKBitmap? bitmap = null;
            try
            {
                bitmap = new SKBitmap(codec.Info.Width, codec.Info.Height, !requiresTransparencyHack);

                // decode
                _ = codec.GetPixels(bitmap.Info, bitmap.GetPixels());

                origin = codec.EncodedOrigin;

                return bitmap!;
            }
            catch (Exception e)
            {
                _logger.LogError(e, "Detected intermediary error decoding image {0}", path);
                bitmap?.Dispose();
                throw;
            }
        }

        var resultBitmap = SKBitmap.Decode(NormalizePath(path));

        if (resultBitmap is null)
        {
            return Decode(path, true, orientation, out origin);
        }

        try
        {
            // If we have to resize these they often end up distorted
            if (resultBitmap.ColorType == SKColorType.Gray8)
            {
                using (resultBitmap)
                {
                    return Decode(path, true, orientation, out origin);
                }
            }

            origin = SKEncodedOrigin.TopLeft;
            return resultBitmap;
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Detected intermediary error decoding image {0}", path);
            resultBitmap?.Dispose();
            throw;
        }
    }

    private static void ThrowIfMultiFrame(SKCodec codec)
    {
        if (codec.FrameCount != 0)
        {
            throw new ArgumentException("Cannot decode images with multiple frames");
        }
    }

    private static bool RequiresCleanDecode(CleanDecodeFlags flags)
    {
        return flags.RequiresTransparencyHack || flags.ForceCleanBitmap;
    }

    private static SKEncodedOrigin GetSKEncodedOrigin(ImageOrientation? orientation)
    {
        if (!orientation.HasValue)
        {
            return SKEncodedOrigin.Default;
        }

        return (SKEncodedOrigin)orientation.Value;
    }

    private SKBitmap? GetBitmap(string path, bool autoOrient, ImageOrientation? orientation)
    {
        if (autoOrient)
        {
            var bitmap = Decode(path, true, orientation, out var origin);

            if (bitmap is not null && origin != SKEncodedOrigin.TopLeft)
            {
                using (bitmap)
                {
                    return OrientImage(bitmap, origin);
                }
            }

            return bitmap;
        }

        return Decode(path, false, orientation, out _);
    }

    private readonly record struct CleanDecodeFlags(bool RequiresTransparencyHack, bool ForceCleanBitmap);
}
