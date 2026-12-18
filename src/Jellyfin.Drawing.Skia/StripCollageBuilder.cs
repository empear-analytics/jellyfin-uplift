using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using SkiaSharp;
using SkiaSharp.HarfBuzz;

namespace Jellyfin.Drawing.Skia;

/// <summary>
/// Used to build collages of multiple images arranged in vertical strips.
/// </summary>
public partial class StripCollageBuilder
{
    private readonly SkiaEncoder _skiaEncoder;

    /// <summary>
    /// Initializes a new instance of the <see cref="StripCollageBuilder"/> class.
    /// </summary>
    /// <param name="skiaEncoder">The encoder to use for building collages.</param>
    public StripCollageBuilder(SkiaEncoder skiaEncoder)
    {
        _skiaEncoder = skiaEncoder;
    }

    [GeneratedRegex(@"\p{IsArabic}|\p{IsArmenian}|\p{IsHebrew}|\p{IsSyriac}|\p{IsThaana}")]
    private static partial Regex IsRtlTextRegex();

    /// <summary>
    /// Check which format an image has been encoded with using its filename extension.
    /// </summary>
    /// <param name="outputPath">The path to the image to get the format for.</param>
    /// <returns>The image format.</returns>
    public static SKEncodedImageFormat GetEncodedFormat(string outputPath)
    {
        ArgumentNullException.ThrowIfNull(outputPath);

        var ext = Path.GetExtension(outputPath.AsSpan());

        if (ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase))
        {
            return SKEncodedImageFormat.Jpeg;
        }

        if (ext.Equals(".webp", StringComparison.OrdinalIgnoreCase))
        {
            return SKEncodedImageFormat.Webp;
        }

        if (ext.Equals(".gif", StringComparison.OrdinalIgnoreCase))
        {
            return SKEncodedImageFormat.Gif;
        }

        if (ext.Equals(".bmp", StringComparison.OrdinalIgnoreCase))
        {
            return SKEncodedImageFormat.Bmp;
        }

        // default to png
        return SKEncodedImageFormat.Png;
    }

    /// <summary>
    /// Create a square collage.
    /// </summary>
    /// <param name="paths">The paths of the images to use in the collage.</param>
    /// <param name="outputPath">The path at which to place the resulting collage image.</param>
    /// <param name="width">The desired width of the collage.</param>
    /// <param name="height">The desired height of the collage.</param>
    public void BuildSquareCollage(IReadOnlyList<string> paths, string outputPath, int width, int height)
    {
        using var bitmap = BuildSquareCollageBitmap(paths, width, height);
        using var outputStream = new SKFileWStream(outputPath);
        using var pixmap = new SKPixmap(new SKImageInfo(width, height), bitmap.GetPixels());
        pixmap.Encode(outputStream, GetEncodedFormat(outputPath), 90);
    }

    /// <summary>
    /// Create a thumb collage.
    /// </summary>
    /// <param name="paths">The paths of the images to use in the collage.</param>
    /// <param name="outputPath">The path at which to place the resulting image.</param>
    /// <param name="width">The desired width of the collage.</param>
    /// <param name="height">The desired height of the collage.</param>
    /// <param name="libraryName">The name of the library to draw on the collage.</param>
    public void BuildThumbCollage(IReadOnlyList<string> paths, string outputPath, int width, int height, string? libraryName)
    {
        using var bitmap = BuildThumbCollageBitmap(paths, width, height, libraryName);
        using var outputStream = new SKFileWStream(outputPath);
        using var pixmap = new SKPixmap(new SKImageInfo(width, height), bitmap.GetPixels());
        pixmap.Encode(outputStream, GetEncodedFormat(outputPath), 90);
    }

    private SKBitmap BuildThumbCollageBitmap(IReadOnlyList<string> paths, int width, int height, string? libraryName)
    {
        var bitmap = new SKBitmap(width, height);

        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Black);

        using var backdrop = SkiaHelper.GetNextValidImage(_skiaEncoder, paths, 0, out _);
        if (backdrop is null)
        {
            return bitmap;
        }

        // resize to the same aspect as the original
        var backdropHeight = Math.Abs(width * backdrop.Height / backdrop.Width);
        using var resizedBackdrop = SkiaEncoder.ResizeImage(backdrop, new SKImageInfo(width, backdropHeight, backdrop.ColorType, backdrop.AlphaType, backdrop.ColorSpace));
        using var paint = new SKPaint();
        // draw the backdrop
        canvas.DrawImage(resizedBackdrop, 0, 0, SkiaEncoder.DefaultSamplingOptions, paint);

        // draw shadow rectangle
        using var paintColor = new SKPaint();
        paintColor.Color = SKColors.Black.WithAlpha(0x78);
        paintColor.Style = SKPaintStyle.Fill;
        canvas.DrawRect(0, 0, width, height, paintColor);

        var typeFace = SkiaEncoder.DefaultTypeFace;

        // draw library name
        using var textFont = new SKFont();
        textFont.Size = 112;
        textFont.Typeface = typeFace;
        using var textPaint = new SKPaint();
        textPaint.Color = SKColors.White;
        textPaint.Style = SKPaintStyle.Fill;
        textPaint.IsAntialias = true;

        // scale down text to 90% of the width if text is larger than 95% of the width
        var textWidth = textFont.MeasureText(libraryName);
        if (textWidth > width * 0.95)
        {
            textFont.Size = 0.9f * width * textFont.Size / textWidth;
        }

        if (string.IsNullOrWhiteSpace(libraryName))
        {
            return bitmap;
        }

        var realWidth = DrawText(null, new TextPosition(0, (height / 2f) + (textFont.Metrics.XHeight / 2)), new TextSpan(libraryName, textPaint, textFont));
        if (realWidth > width * 0.95)
        {
            textFont.Size = 0.9f * width * textFont.Size / realWidth;
            realWidth = DrawText(null, new TextPosition(0, (height / 2f) + (textFont.Metrics.XHeight / 2)), new TextSpan(libraryName, textPaint, textFont));
        }

        var padding = (width - realWidth) / 2;

        if (IsRtlTextRegex().IsMatch(libraryName))
        {
            DrawText(canvas, new TextPosition(width - padding, (height / 2f) + (textFont.Metrics.XHeight / 2)), new TextSpan(libraryName, textPaint, textFont), true);
        }
        else
        {
            DrawText(canvas, new TextPosition(padding, (height / 2f) + (textFont.Metrics.XHeight / 2)), new TextSpan(libraryName, textPaint, textFont));
        }

        return bitmap;
    }

    private SKBitmap BuildSquareCollageBitmap(IReadOnlyList<string> paths, int width, int height)
    {
        var bitmap = new SKBitmap(width, height);
        var imageIndex = 0;
        var cellWidth = width / 2;
        var cellHeight = height / 2;

        using var canvas = new SKCanvas(bitmap);
        for (var x = 0; x < 2; x++)
        {
            for (var y = 0; y < 2; y++)
            {
                using var currentBitmap = SkiaHelper.GetNextValidImage(_skiaEncoder, paths, imageIndex, out int newIndex);
                imageIndex = newIndex;

                if (currentBitmap is null)
                {
                    continue;
                }

                // Scale image
                var imageInfo = new SKImageInfo(cellWidth, cellHeight, currentBitmap.ColorType, currentBitmap.AlphaType, currentBitmap.ColorSpace);
                using var resizeImage = SkiaEncoder.ResizeImage(currentBitmap, imageInfo);
                using var paint = new SKPaint();

                // draw this image into the strip at the next position
                var xPos = x * cellWidth;
                var yPos = y * cellHeight;
                canvas.DrawImage(resizeImage, xPos, yPos, SkiaEncoder.DefaultSamplingOptions, paint);
            }
        }

        return bitmap;
    }

    /// <summary>
    /// Draw shaped text with given SKPaint.
    /// </summary>
    /// <param name="canvas">If not null, draw text to this canvas, otherwise only measure the text width.</param>
    /// <param name="position">The x and y position of the canvas to draw text.</param>
    /// <param name="span">The text to draw, with the SKPaint and SKFont to style it.</param>
    /// <param name="alignment">The alignment of the text. Default aligns to left.</param>
    /// <returns>The width of the text.</returns>
    private static float MeasureAndDrawText(SKCanvas? canvas, TextPosition position, TextSpan span, SKTextAlign alignment = SKTextAlign.Left)
    {
        var width = span.TextFont.MeasureText(span.Text);
        canvas?.DrawShapedText(span.Text, position.X, position.Y, alignment, span.TextFont, span.TextPaint);
        return width;
    }

    /// <summary>
    /// Draw shaped text with given SKPaint, search defined type faces to render as many texts as possible.
    /// </summary>
    /// <param name="canvas">If not null, draw text to this canvas, otherwise only measure the text width.</param>
    /// <param name="position">The x and y position of the canvas to draw text.</param>
    /// <param name="span">The text to draw, with the SKPaint and SKFont to style it.</param>
    /// <param name="isRtl">If true, render from right to left.</param>
    /// <returns>The width of the text.</returns>
    private static float DrawText(SKCanvas? canvas, TextPosition position, TextSpan span, bool isRtl = false)
    {
        float width = 0;
        var alignment = isRtl ? SKTextAlign.Right : SKTextAlign.Left;

        if (span.TextFont.ContainsGlyphs(span.Text))
        {
            // Current font can render all characters in text
            return MeasureAndDrawText(canvas, position, span, alignment);
        }

        // Iterate over all text elements using TextElementEnumerator
        // We cannot use foreach here because a human-readable character (grapheme cluster) can be multiple code points
        // We cannot render character by character because glyphs do not always have same width
        // And the result will look very unnatural due to the width difference and missing natural spacing
        var start = 0;
        var enumerator = StringInfo.GetTextElementEnumerator(span.Text);
        var textContext = new TextContext(canvas, position, span, isRtl, alignment);
        while (enumerator.MoveNext())
        {
            var progress = DrawTextElement(textContext, enumerator, new TextProgress(width, start));
            width = progress.Width;
            start = progress.Start;
        }

        // Render the remaining text that current fonts can render
        if (start < span.Text.Length)
        {
            width += MeasureAndDrawText(canvas, new TextPosition(MoveX(position.X, width), position.Y), new TextSpan(span.Text[start..], span.TextPaint, span.TextFont), alignment);
        }

        return width;
        float MoveX(float currentX, float dWidth) => isRtl ? currentX - dWidth : currentX + dWidth;

        TextProgress DrawTextElement(TextContext context, TextElementEnumerator enumerator, TextProgress current)
        {
            var width = current.Width;
            var start = current.Start;
            bool notAtEnd;
            var textElement = enumerator.GetTextElement();
            if (context.Span.TextFont.ContainsGlyphs(textElement))
            {
                return new TextProgress(width, start);
            }

            // If we get here, we have a text element which cannot be rendered with current font
            // Draw previous characters which can be rendered with current font
            if (start != enumerator.ElementIndex)
            {
                var regularText = context.Span.Text.Substring(start, enumerator.ElementIndex - start);
                width += MeasureAndDrawText(context.Canvas, new TextPosition(MoveX(context.Position.X, width), context.Position.Y), new TextSpan(regularText, context.Span.TextPaint, context.Span.TextFont), context.Alignment);
                start = enumerator.ElementIndex;
            }

            // Search for next point where current font can render the character there
            while ((notAtEnd = enumerator.MoveNext()) && !context.Span.TextFont.ContainsGlyphs(enumerator.GetTextElement()))
            {
                // Do nothing, just move enumerator to the point where current font can render the character
            }

            // Now we have a substring that should pick another font
            // The enumerator may or may not be already at the end of the string
            var subtext = notAtEnd
                ? context.Span.Text.Substring(start, enumerator.ElementIndex - start)
                : context.Span.Text[start..];

            var fallbackContext = new FallbackContext(context.Canvas, context.Position, context.Span, context.IsRtl, context.Alignment, start);
            width += DrawFallbackOrCurrentFont(fallbackContext, textElement, subtext, width);

            start = notAtEnd ? enumerator.ElementIndex : context.Span.Text.Length;

            return new TextProgress(width, start);
        }

        float DrawFallbackOrCurrentFont(FallbackContext context, string textElement, string subtext, float width)
        {
            var fallback = SkiaEncoder.GetFontForCharacter(textElement);

            if (fallback is not null)
            {
                using var fallbackTextFont = new SKFont();
                fallbackTextFont.Size = context.Span.TextFont.Size;
                fallbackTextFont.Typeface = fallback;
                using var fallbackTextPaint = new SKPaint();
                fallbackTextPaint.Color = context.Span.TextPaint.Color;
                fallbackTextPaint.Style = context.Span.TextPaint.Style;
                fallbackTextPaint.IsAntialias = context.Span.TextPaint.IsAntialias;

                // Do the search recursively to select all possible fonts
                return DrawText(context.Canvas, new TextPosition(MoveX(context.Position.X, width), context.Position.Y), new TextSpan(subtext, fallbackTextPaint, fallbackTextFont), context.IsRtl);
            }
            else
            {
                // Used up all fonts and no fonts can be found, just use current font
                return MeasureAndDrawText(context.Canvas, new TextPosition(MoveX(context.Position.X, width), context.Position.Y), new TextSpan(context.Span.Text[context.Start..], context.Span.TextPaint, context.Span.TextFont), context.Alignment);
            }
        }
    }

    private readonly record struct TextPosition(float X, float Y);

    private readonly record struct TextSpan(string Text, SKPaint TextPaint, SKFont TextFont);

    private readonly record struct TextContext(SKCanvas? Canvas, TextPosition Position, TextSpan Span, bool IsRtl, SKTextAlign Alignment);

    private readonly record struct TextProgress(float Width, int Start);

    private readonly record struct FallbackContext(SKCanvas? Canvas, TextPosition Position, TextSpan Span, bool IsRtl, SKTextAlign Alignment, int Start);
}
