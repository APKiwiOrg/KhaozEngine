using System;

namespace KhaozEngine.TileWorld.Editing;

internal static class TileCornerBlur
{
    internal static void Apply(TileWorldDocument doc, TileRect rect, int plane, int iterations, short[] result)
    {
        int stride = rect.Width + 2, rows = rect.Height + 2;
        var padded = new short[stride * rows];
        TileWorldRowReader.ReadCorners(doc, new TileRect(rect.X - 1, rect.Z - 1, stride, rows), plane, padded);

        for (int pass = 0; pass < iterations; pass++)
        {
            if (pass > 0)
                for (int row = 0; row < rect.Height; row++)
                    result.AsSpan(row * rect.Width, rect.Width).CopyTo(padded.AsSpan((row + 1) * stride + 1));

            for (int row = 0; row < rect.Height; row++)
            {
                var south = padded.AsSpan(row * stride, stride);
                var middle = padded.AsSpan((row + 1) * stride, stride);
                var north = padded.AsSpan((row + 2) * stride, stride);
                var output = result.AsSpan(row * rect.Width, rect.Width);
                for (int col = 0; col < output.Length; col++)
                {
                    int sum = south[col] + south[col + 1] + south[col + 2]
                        + middle[col] + middle[col + 1] + middle[col + 2]
                        + north[col] + north[col + 1] + north[col + 2];
                    // A sum divided by nine cannot land exactly on a half.
                    output[col] = (short)((sum + (sum < 0 ? -4 : 4)) / 9);
                }
            }
        }
    }
}
