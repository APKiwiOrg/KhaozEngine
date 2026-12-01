using System;
using System.Buffers.Binary;
using static KhaozEngine.Render2D.ImageDecodeAdmission;

namespace KhaozEngine.Render2D;

internal readonly record struct PngDecodeLayout(int BitDepth, int ColorType, bool Interlaced, PngCompressedLayout Compressed)
{
    internal static ImageDecodeHeader Read(ReadOnlySpan<byte> encoded)
    {
        var chunks = encoded[PngChunks.SignatureLength..];
        var compressed = PngCompressedLayout.Measure(chunks);
        if (!PngChunks.TryRead(chunks, out uint type, out var ihdr) || type != PngChunks.Header || ihdr.Length != 13)
            throw Invalid("PNG has no complete IHDR.");

        int width = BinaryPrimitives.ReadInt32BigEndian(ihdr);
        int height = BinaryPrimitives.ReadInt32BigEndian(ihdr[4..]);
        int depth = ihdr[8];
        int color = ihdr[9];
        int channels = color switch { 0 => 1, 2 => 3, 3 => 4, 4 => 2, 6 => 4, _ => 0 };
        if (width <= 0 || height <= 0 || channels == 0 || depth is not (1 or 2 or 4 or 8 or 16) ||
            (depth < 8 && color is not (0 or 3)) || (depth == 16 && color == 3) ||
            ihdr[10] != 0 || ihdr[11] != 0 || ihdr[12] > 1)
            throw Invalid("PNG header is invalid.");

        return new(new(width, height, channels, encoded.Length), new(depth, color, ihdr[12] == 1, compressed), default);
    }

    internal long PeakBytes(ImageDecodeInfo info, long? inflatedBytes = null)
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

        long exactInflate = Allocation(filteredBytes);
        long convert = rasterChannels == 4 ? raster : checked(raster + Allocation(bytesPerSample * destination));
        long reduce = BitDepth == 16 ? checked(Allocation(2 * destination) + Allocation(destination)) : 0;
        long native = checked(destination + Math.Max(exactInflate + Math.Max(Allocation(Compressed.IdatBytes), reconstruct),
            Math.Max(convert, reduce)));

        if (inflatedBytes is long counted && counted < filteredBytes)
            throw Invalid("PNG has fewer inflated bytes than its scanline layout requires.");

        long initial = checked((DivideUp((long)info.Width * BitDepth, 8) * channels + 1) * info.Height);
        long capacity = PngCompressedLayout.Grow(initial, inflatedBytes ?? filteredBytes);
        long buffer = Allocation(capacity);
        long growth = capacity == initial ? buffer : checked(Allocation(capacity / 2) + buffer);
        long temp = PngCompressedLayout.TransferCost(Compressed.ManagedTransfer);
        long inflate = checked(Allocation(Compressed.ManagedIdat) + growth + temp);
        long filter = checked(buffer + reconstruct + temp);
        long conversion = checked(convert + temp + (ColorType == 3 ? buffer : 0));
        long copy = checked(2 * Allocation(destination));
        // ImageResult.FromMemory holds the encoded copy and the port's stream, context and result objects.
        const int managedObjects = 256;
        long managed = checked(Allocation(Compressed.EnvelopeBytes) + managedObjects +
            Math.Max(Math.Max(Compressed.ManagedAssembly, inflate), Math.Max(filter, Math.Max(conversion, Math.Max(reduce + temp, copy)))));
        return Math.Max(native, managed);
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
