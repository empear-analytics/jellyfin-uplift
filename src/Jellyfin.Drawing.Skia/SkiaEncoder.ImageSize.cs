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
    /// <exception cref="FileNotFoundException">The path is not valid.</exception>
    public ImageDimensions GetImageSize(string path)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("File not found", path);
        }

        var extension = Path.GetExtension(path.AsSpan());
        if (extension.Equals(".svg", StringComparison.OrdinalIgnoreCase))
        {
            if (!SvgSecurityValidator.IsSafe(path, out var reason))
            {
                _logger.LogError("Refusing to determine dimensions for SVG {FilePath}: {Reason}", path, reason);
                return default;
            }

            using var svg = new SKSvg();
            try
            {
                using var picture = svg.Load(path);
                if (picture is null)
                {
                    _logger.LogError("Unable to determine image dimensions for {FilePath}", path);
                    return default;
                }

                return new ImageDimensions(Convert.ToInt32(picture.CullRect.Width), Convert.ToInt32(picture.CullRect.Height));
            }
            catch (FormatException skiaColorException)
            {
                // This exception is known to be thrown on vector images that define custom styles
                // Skia SVG is not able to handle that and as the repository is quite stale and has not received updates we just catch them
                _logger.LogDebug(skiaColorException, "There was a issue loading the requested svg file");
                return default;
            }
        }

        return GetRasterImageSize(path);
    }

    private ImageDimensions GetRasterImageSize(string path)
    {
        var safePath = NormalizePath(path);
        if (new FileInfo(safePath).Length == 0)
        {
            _logger.LogDebug("Skip zero‑byte image {FilePath}", path);
            return default;
        }

        SKCodec? codec = null;
        bool isSafePathTemp = !string.Equals(Path.GetFullPath(safePath), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase);
        try
        {
            codec = SKCodec.Create(safePath, out var result);
            return GetCodecImageSize(codec, result, path, safePath);
        }
        finally
        {
            try
            {
                codec?.Dispose();
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Error by closing codec for {FilePath}", safePath);
            }

            if (isSafePathTemp)
            {
                try
                {
                    if (File.Exists(safePath))
                    {
                        File.Delete(safePath);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Unable to remove temporary file '{TempPath}'", safePath);
                }
            }
        }
    }

    private ImageDimensions GetCodecImageSize(SKCodec codec, SKCodecResult result, string path, string safePath)
    {
        switch (result)
        {
            case SKCodecResult.Success:
            // Skia/SkiaSharp edge‑case: when the image header is parsed but the actual pixel
            // decode fails (truncated JPEG/PNG, exotic ICC/EXIF, CMYK without color‑transform, etc.)
            // `SKCodec.Create` returns a *non‑null* codec together with
            // SKCodecResult.InternalError.  The header still contains valid dimensions,
            // which is all we need here – so we fall back to them instead of aborting.
            // See e.g. Skia bugs #4139, #6092.
            case SKCodecResult.InternalError when codec is not null:
                var info = codec.Info;
                return new ImageDimensions(info.Width, info.Height);

            case SKCodecResult.Unimplemented:
                _logger.LogDebug("Image format not supported: {FilePath}", path);
                return default;

            default:
                {
                    var boundsInfo = SKBitmap.DecodeBounds(safePath);
                    if (boundsInfo.Width > 0 && boundsInfo.Height > 0)
                    {
                        return new ImageDimensions(boundsInfo.Width, boundsInfo.Height);
                    }

                    _logger.LogWarning(
                        "Unable to determine image dimensions for {FilePath}: {SkCodecResult}",
                        path,
                        result);

                    return default;
                }
        }
    }

    private bool RequiresSpecialCharacterHack(string path)
    {
        for (int i = 0; i < path.Length; i++)
        {
            if (char.GetUnicodeCategory(path[i]) == UnicodeCategory.OtherLetter)
            {
                return true;
            }
        }

        return path.HasDiacritics();
    }

    private string NormalizePath(string path)
    {
        if (!RequiresSpecialCharacterHack(path))
        {
            return path;
        }

        var tempPath = Path.Join(_appPaths.TempDirectory, string.Concat("skia_", Guid.NewGuid().ToString(), Path.GetExtension(path.AsSpan())));
        var directory = Path.GetDirectoryName(tempPath) ?? throw new ResourceNotFoundException($"Provided path ({tempPath}) is not valid.");
        Directory.CreateDirectory(directory);
        File.Copy(path, tempPath, true);

        return tempPath;
    }
}
