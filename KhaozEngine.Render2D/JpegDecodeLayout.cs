using System;
using System.Buffers.Binary;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Render2D.ImageDecodeAdmission;

namespace KhaozEngine.Render2D;

internal readonly record struct JpegDecodeLayout(bool Progressive, int BlocksPerMcu, int MaxHorizontal, int MaxVertical)
{
    internal static ImageDecodeHeader Read(ReadOnlySpan<byte> encoded)
    {
        int offset = 2;
        while (offset < encoded.Length)
        {
            if (encoded[offset++] != 255)
                throw Invalid("JPEG marker is incomplete.");
            while (offset < encoded.Length && encoded[offset] == 255)
                offset++;
            if (offset == encoded.Length)
                break;

            int marker = encoded[offset++];
            if (marker is 0xd8 or 0x01 || marker is >= 0xd0 and <= 0xd7)
                continue;
            if (marker is 0xd9 or 0xda || encoded.Length - offset < 2)
                break;

            int length = BinaryPrimitives.ReadUInt16BigEndian(encoded[offset..]);
            if (length < 2 || length > encoded.Length - offset)
                throw Invalid("JPEG segment is incomplete.");
            if (marker is 0xc0 or 0xc1 or 0xc2)
                return ReadFrame(encoded.Slice(offset, length), encoded.Length, marker == 0xc2);
            offset += length;
        }

        throw Invalid("JPEG has no frame header.");
    }

    private static ImageDecodeHeader ReadFrame(ReadOnlySpan<byte> frame, int encodedBytes, bool progressive)
    {
        if (frame.Length < 8 || frame[2] != 8)
            throw Invalid("JPEG requires a complete 8-bit frame.");
        int height = BinaryPrimitives.ReadUInt16BigEndian(frame[3..]);
        int width = BinaryPrimitives.ReadUInt16BigEndian(frame[5..]);
        int channels = frame[7];
        if (width == 0 || height == 0 || channels is not (1 or 3 or 4) || frame.Length != 8 + 3 * channels)
            throw Invalid("JPEG frame dimensions or component table is invalid.");

        int maxHorizontal = 0, maxVertical = 0, blocks = 0;
        for (int component = 0; component < channels; component++)
        {
            int factors = frame[9 + 3 * component];
            int horizontal = factors >> 4, vertical = factors & 15;
            if (horizontal is < 1 or > 4 || vertical is < 1 or > 4)
                throw Invalid("JPEG sampling factor is invalid.");
            maxHorizontal = Math.Max(maxHorizontal, horizontal);
            maxVertical = Math.Max(maxVertical, vertical);
            blocks += horizontal * vertical;
        }

        for (int component = 0; component < channels; component++)
        {
            int factors = frame[9 + 3 * component];
            if (maxHorizontal % (factors >> 4) != 0 || maxVertical % (factors & 15) != 0)
                throw Invalid("JPEG sampling ratios must be integral.");
        }

        return new(new(width, height, channels, encodedBytes), default,
            new(progressive, blocks, maxHorizontal, maxVertical));
    }

    internal long PeakBytes(ImageDecodeInfo info)
    {
        long destination = 4L * info.Width * info.Height;
        long paddedSamples = DivideUp(info.Width, 8 * MaxHorizontal) * DivideUp(info.Height, 8 * MaxVertical) *
            64 * BlocksPerMcu;
        long planeOverhead = info.Channels * Allocation(15);
        long planes = paddedSamples + planeOverhead;
        long coefficients = Progressive ? 2 * paddedSamples + planeOverhead : 0;
        long resampleAndConvert = info.Channels * Allocation(info.Width + 3L) + Allocation(destination + 1);
        return destination + Allocation(KhaozNative.KHAOZ_IMAGE_JPEG_WORKSPACE_BYTES) + planes +
            Math.Max(coefficients, resampleAndConvert);
    }
}
