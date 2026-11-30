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
        bool afterSegment = false;
        while (offset < encoded.Length)
        {
            int marker = ReadMarker(encoded, ref offset, afterSegment);
            if (marker is 0xc3 or 0xc5 or 0xc6 or 0xc7 or 0xc9 or 0xca or 0xcb or 0xcd or 0xce or 0xcf or 0xf7)
                throw new ImageDecodeRefusal(ImageDecodeStatus.Unsupported, "JPEG frame type is unsupported.");
            bool frame = marker is 0xc0 or 0xc1 or 0xc2;
            if (!frame && marker is not (>= 0xe0 and <= 0xef or 0xc4 or 0xdb or 0xdd or 0xfe))
                throw Invalid("JPEG has an invalid marker before its frame.");
            if (encoded.Length - offset < 2)
                throw Invalid("JPEG segment is incomplete.");

            int length = BinaryPrimitives.ReadUInt16BigEndian(encoded[offset..]);
            if (length < 2 || length > encoded.Length - offset || (marker == 0xdd && length != 4))
                throw Invalid("JPEG segment length is invalid.");
            if (frame)
                return ReadFrame(encoded.Slice(offset, length), encoded.Length, marker == 0xc2);
            offset += length;
            afterSegment = true;
        }

        throw Invalid("JPEG has no frame header.");
    }

    private static int ReadMarker(ReadOnlySpan<byte> encoded, ref int offset, bool afterSegment)
    {
        if (afterSegment)
        {
            int relative = encoded[offset..].IndexOf((byte)255);
            if (relative < 0)
                return -1;
            offset += relative;
        }
        if (encoded[offset++] != 255)
            return -1;
        while (offset < encoded.Length && encoded[offset] == 255)
            offset++;
        return offset < encoded.Length ? encoded[offset++] : -1;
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
        long fixedWorkspace = Allocation(KhaozNative.KHAOZ_IMAGE_JPEG_WORKSPACE_BYTES);
        long native = destination + fixedWorkspace + planes + Math.Max(coefficients, resampleAndConvert);
        long managed = Allocation(info.EncodedBytes) + Math.Max(fixedWorkspace + planes + coefficients + resampleAndConvert,
            Allocation(destination) + Allocation(destination + 1));
        return Math.Max(native, managed);
    }
}
