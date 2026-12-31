using System;
using System.Numerics;
using KhaozEngine.Render2D;

namespace KhaozEngine.Gui.Styles;

internal static class ThemePictureTone
{
    internal static Vector4 Sample(in ImageRgba image)
    {
        int columns = Math.Min(image.Width, 16), rows = Math.Min(image.Height, 16);
        Vector4 total = default;
        for (int row = 0; row < rows; row++)
        for (int column = 0; column < columns; column++)
        {
            int x = (int)((2L * column + 1) * image.Width / (2 * columns));
            int y = (int)((2L * row + 1) * image.Height / (2 * rows));
            int offset = (y * image.Width + x) * 4;
            int alpha = image.Pixels[offset + 3];
            total += new Vector4(image.Pixels[offset] * alpha, image.Pixels[offset + 1] * alpha,
                image.Pixels[offset + 2] * alpha, alpha);
        }

        if (total.W == 0) return default;
        float rgb = 1 / (255 * total.W);
        return new(total.X * rgb, total.Y * rgb, total.Z * rgb, total.W / (255 * columns * rows));
    }
}
