using System;
using System.Buffers.Binary;
using static KhaozEngine.Render2D.ImageDecodeAdmission;

namespace KhaozEngine.Render2D;

internal readonly record struct PngDecodeLayout(int BitDepth, int ColorType, bool Interlaced)
{
    internal static ImageDecodeHeader Read(ReadOnlySpan<byte> encoded)
    {
        if (BinaryPrimitives.ReadUInt32BigEndian(encoded[8..]) != 13 ||
            !encoded.Slice(12, 4).SequenceEqual("IHDR"u8))
            throw Invalid("PNG has no complete IHDR.");

        int width = BinaryPrimitives.ReadInt32BigEndian(encoded[16..]);
        int height = BinaryPrimitives.ReadInt32BigEndian(encoded[20..]);
        int depth = encoded[24];
        int color = encoded[25];
        int channels = color switch { 0 => 1, 2 => 3, 3 => 4, 4 => 2, 6 => 4, _ => 0 };
        if (width <= 0 || height <= 0 || channels == 0 || depth is not (1 or 2 or 4 or 8 or 16) ||
            (depth < 8 && color is not (0 or 3)) || (depth == 16 && color == 3) ||
            encoded[26] != 0 || encoded[27] != 0 || encoded[28] > 1)
            throw Invalid("PNG header is invalid.");

        return new(new(width, height, channels, encoded.Length), new(depth, color, encoded[28] == 1), default);
    }

    internal long PeakBytes(ImageDecodeInfo info)
    {
        int channels = ColorType == 3 ? 1 : info.Channels;
        int rasterChannels = ColorType is 0 or 2 ? channels + 1 : channels;
        int bytesPerSample = BitDepth == 16 ? 2 : 1;
        int rasterBytesPerPixel = rasterChannels * bytesPerSample;
        long pixels = checked((long)info.Width * info.Height);
        long destination = checked(4 * pixels);
        long raster = Allocation(checked(pixels * rasterBytesPerPixel));

        long filteredBytes;
        long reconstruct;
        if (Interlaced)
        {
            (filteredBytes, long largestPass) = Adam7(info, channels * BitDepth, rasterBytesPerPixel);
            reconstruct = checked(raster + largestPass);
        }
        else
        {
            (filteredBytes, reconstruct) = Pass(info.Width, info.Height, channels * BitDepth, rasterBytesPerPixel);
        }

        long inflated = Allocation(filteredBytes);
        long decode = checked(inflated + Math.Max(Allocation(info.EncodedBytes), reconstruct));
        long convert = rasterChannels == 4 ? raster : checked(raster + Allocation(bytesPerSample * destination));
        if (BitDepth == 16)
            convert = Math.Max(convert, checked(Allocation(2 * destination) + Allocation(destination)));
        return checked(destination + Math.Max(decode, convert));
    }

    private static (long FilteredBytes, long Reconstruct) Adam7(ImageDecodeInfo info, int bitsPerPixel, int rasterBytesPerPixel)
    {
        ReadOnlySpan<byte> columnOrigins = [0, 4, 0, 2, 0, 1, 0];
        ReadOnlySpan<byte> rowOrigins = [0, 0, 4, 0, 2, 0, 1];
        ReadOnlySpan<byte> columnSteps = [8, 8, 4, 4, 2, 2, 1];
        ReadOnlySpan<byte> rowSteps = [8, 8, 8, 4, 4, 2, 2];
        long filtered = 0, largest = 0;
        for (int pass = 0; pass < columnOrigins.Length; pass++)
        {
            long width = DivideUp(Math.Max(0, info.Width - columnOrigins[pass]), columnSteps[pass]);
            long height = DivideUp(Math.Max(0, info.Height - rowOrigins[pass]), rowSteps[pass]);
            if (width == 0 || height == 0)
                continue;

            (long bytes, long reconstruct) = Pass(width, height, bitsPerPixel, rasterBytesPerPixel);
            filtered = checked(filtered + bytes);
            largest = Math.Max(largest, reconstruct);
        }

        return (filtered, largest);
    }

    private static (long FilteredBytes, long Reconstruct) Pass(long width, long height, int bitsPerPixel, int rasterBytesPerPixel)
    {
        long packedRow = DivideUp(width * bitsPerPixel, 8);
        return (checked((packedRow + 1) * height),
            checked(Allocation(width * height * rasterBytesPerPixel) + Allocation(2 * packedRow)));
    }
}
