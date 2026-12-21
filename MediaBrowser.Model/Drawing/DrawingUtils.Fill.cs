using System;
using System.Diagnostics.CodeAnalysis;

namespace MediaBrowser.Model.Drawing
{
    public static partial class DrawingUtils
    {
        /// <summary>
        /// Scale down to fill box.
        /// Returns original size if both width and height are null or zero.
        /// </summary>
        /// <param name="size">The original size object.</param>
        /// <param name="fillWidth">A new fixed width, if desired.</param>
        /// <param name="fillHeight">A new fixed height, if desired.</param>
        /// <returns>A new size object or size.</returns>
        public static ImageDimensions ResizeFill(
            ImageDimensions size,
            int? fillWidth,
            int? fillHeight)
        {
            // Return original size if input is invalid.
            if (IsNullOrZero(fillWidth)
                && IsNullOrZero(fillHeight))
            {
                return size;
            }

            if (IsNullOrZero(fillWidth))
            {
                fillWidth = 1;
            }

            if (IsNullOrZero(fillHeight))
            {
                fillHeight = 1;
            }

            double widthRatio = size.Width / (double)fillWidth;
            double heightRatio = size.Height / (double)fillHeight;
            double scaleRatio = Math.Min(widthRatio, heightRatio);

            // Clamp to current size.
            if (scaleRatio < 1)
            {
                return size;
            }

            int newWidth = Convert.ToInt32(Math.Ceiling(size.Width / scaleRatio));
            int newHeight = Convert.ToInt32(Math.Ceiling(size.Height / scaleRatio));

            return new ImageDimensions(newWidth, newHeight);
        }

        private static bool IsNullOrZero([NotNullWhen(false)] int? value)
        {
            return value is null || value == 0;
        }
    }
}
