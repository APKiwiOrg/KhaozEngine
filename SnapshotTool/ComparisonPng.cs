using System;
using System.IO;
using KhaozEngine.Imaging;

namespace SnapshotTool;

internal readonly record struct ComparisonPng(byte[] Pixels, int Width, int Height)
{
    // Retain the visual PNG decoder's per-axis limit for comparison inputs.
    const int MaxDimension = 1 << 24;

    internal static ComparisonPng Load(string path)
    {
        PngImage png = PngReader.Decode(File.ReadAllBytes(path), Array.MaxLength, outputPixelBytes: 4,
            maxDimension: MaxDimension);
        if (png is { Channels: 4, BitDepth: 8 })
            return new ComparisonPng(png.Bytes, png.Width, png.Height);

        // Keep the high byte of a 16-bit sample so existing golden grids still match at zero tolerance.
        int sampleBytes = png.BitDepth / 8;
        int stride = png.Channels * sampleBytes;
        bool grey = png.Channels <= 2;
        bool hasAlpha = png.Channels is 2 or 4;
        byte[] rgba = new byte[checked(png.Width * png.Height * 4)];
        for (int source = 0, target = 0; target < rgba.Length; source += stride, target += 4)
        {
            byte first = png.Bytes[source];
            rgba[target] = first;
            rgba[target + 1] = grey ? first : png.Bytes[source + sampleBytes];
            rgba[target + 2] = grey ? first : png.Bytes[source + 2 * sampleBytes];
            rgba[target + 3] = hasAlpha ? png.Bytes[source + stride - sampleBytes] : byte.MaxValue;
        }
        return new ComparisonPng(rgba, png.Width, png.Height);
    }
}
