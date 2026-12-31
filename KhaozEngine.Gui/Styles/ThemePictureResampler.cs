using System;
using System.Numerics;
using KhaozEngine.Render2D;

namespace KhaozEngine.Gui.Styles;

internal static class ThemePictureResampler
{
    internal static void Write(ThemePicture picture, ThemePictureLayout layout, ImageRgba image, int frame,
        Span<byte> page, int stride, ThemeAtlasRect destination)
    {
        int width = image.Width / picture.Frames.Columns, height = image.Height / picture.Frames.Rows;
        int sourceX = frame % picture.Frames.Columns * width, sourceY = frame / picture.Frames.Columns * height;
        ThemeEdges margin = picture.Margin, cut = picture.Parts > 1 ? picture.Cut : default;
        double[] xEdges = layout.X.SampleEdges(width, picture.Density, margin.Left, margin.Right, cut.Left, cut.Right);
        double[] yEdges = layout.Y.SampleEdges(height, picture.Density, margin.Top, margin.Bottom, cut.Top, cut.Bottom);
        for (int y = 0; y < layout.Y.Pixels; y++)
        {
            int row = ((destination.Y + 1 + y) * stride + destination.X + 1) * 4;
            Span<byte> target = page.Slice(row, layout.X.Pixels * 4);
            (double top, double bottom) = Interval(yEdges, y, height);
            for (int x = 0; x < layout.X.Pixels; x++)
            {
                (double left, double right) = Interval(xEdges, x, width);
                Vector4 pixel = Average(image, sourceX, sourceY, left, top, right, bottom);
                target[x * 4] = Quantize(pixel.X);
                target[x * 4 + 1] = Quantize(pixel.Y);
                target[x * 4 + 2] = Quantize(pixel.Z);
                target[x * 4 + 3] = Quantize(pixel.W);
            }
            target[..4].CopyTo(page.Slice(row - 4, 4));
            target[^4..].CopyTo(page.Slice(row + target.Length, 4));
        }
        int topRow = (destination.Y * stride + destination.X) * 4, rowBytes = destination.Width * 4;
        int bottomRow = topRow + (destination.Height - 1) * stride * 4;
        page.Slice(topRow + stride * 4, rowBytes).CopyTo(page.Slice(topRow, rowBytes));
        page.Slice(bottomRow - stride * 4, rowBytes).CopyTo(page.Slice(bottomRow, rowBytes));
    }

    private static (double Start, double End) Interval(double[] edges, int pixel, int extent)
    {
        double start = edges[pixel], end = edges[pixel + 1];
        if (end > start) return (start, end);
        return (Math.Clamp((int)start, 0, extent - 1), Math.Clamp((int)start + 1, 1, extent));
    }

    private static Vector4 Average(ImageRgba image, int x, int y, double left, double top, double right, double bottom)
    {
        Vector4 sum = default;
        double area = (right - left) * (bottom - top);
        for (int sy = (int)top; sy < (int)Math.Ceiling(bottom); sy++)
        {
            double overlapY = Math.Min(bottom, sy + 1) - Math.Max(top, sy);
            for (int sx = (int)left; sx < (int)Math.Ceiling(right); sx++)
            {
                double overlapX = Math.Min(right, sx + 1) - Math.Max(left, sx);
                int at = ((y + sy) * image.Width + x + sx) * 4;
                float alpha = image.Pixels[at + 3];
                float premultiply = alpha / 255;
                sum += new Vector4(image.Pixels[at] * premultiply, image.Pixels[at + 1] * premultiply,
                    image.Pixels[at + 2] * premultiply, alpha) * (float)(overlapX * overlapY / area);
            }
        }
        return sum;
    }

    private static byte Quantize(float channel) => (byte)Math.Clamp(ThemePixels.Round(channel), 0, 255);
}
