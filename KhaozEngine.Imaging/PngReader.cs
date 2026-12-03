using System;
using System.IO;
using System.IO.Compression;

namespace KhaozEngine.Imaging;

/// <summary>
/// Decoder for every PNG colour type and bit depth, noninterlaced or Adam7-interlaced. Palette and
/// greyscale images below 8 bits decode to 8-bit samples. All other samples keep their stored depth.
/// </summary>
public static class PngReader
{
    /// <summary>Maximum filtered, decoded, or transparency-expanded sample bytes accepted from one image.</summary>
    public const int MaxDecodedBytes = 256 * 1024 * 1024;

    private static ReadOnlySpan<byte> Signature => new byte[] { 0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a };

    /// <summary>
    /// Decodes a complete PNG. Output samples are top-to-bottom in PNG channel order, deinterlaced when the image
    /// is Adam7. Greyscale and RGB transparency chunks add an alpha channel. A palette image expands to 8-bit RGB,
    /// or to RGBA when it carries a tRNS chunk. Greyscale at 1, 2 or 4 bits scales to 8 bits as
    /// <c>value * 255 / (2^depth - 1)</c>. A 16-bit sample remains two bytes, most-significant byte first.
    /// </summary>
    /// <exception cref="PngDecodeDataException">The PNG is malformed, with a reason and applicable identifiers.</exception>
    /// <exception cref="PngDecodeNotSupportedException">A PNG feature is unsupported, with a reason and its identifiers.</exception>
    public static PngImage Decode(ReadOnlySpan<byte> png) => Decode(png, MaxDecodedBytes);

    internal static PngImage Decode(ReadOnlySpan<byte> png, int maxBytes, int outputPixelBytes = 0,
        int maxDimension = int.MaxValue)
    {
        if (png.Length < Signature.Length || !png[..Signature.Length].SequenceEqual(Signature))
            throw new PngDecodeDataException(PngDecodeRefusal.SignatureInvalid, "invalid PNG signature")
            { AvailableBytes = png.Length };

        int offset = Signature.Length;
        bool sawHeader = false;
        bool sawData = false;
        bool dataEnded = false;
        bool sawEnd = false;
        bool sawPalette = false;
        bool sawTransparency = false;
        Header header = default;
        PngPalette? palette = null;
        PngTransparency? transparency = null;
        using var compressed = new MemoryStream();

        while (offset < png.Length)
        {
            if (png.Length - offset < 12)
                throw new PngDecodeDataException(PngDecodeRefusal.ChunkHeaderTruncated, "truncated PNG chunk")
                { Offset = offset, AvailableBytes = png.Length - offset };
            uint unsignedLength = Read32(png, offset);
            if (unsignedLength > int.MaxValue)
                throw new PngDecodeDataException(PngDecodeRefusal.ChunkLengthUnsupported, "PNG chunk is too large")
                { Offset = offset, DeclaredLength = unsignedLength };
            int length = (int)unsignedLength;
            long end = (long)offset + 12 + length;
            if (end > png.Length)
                throw new PngDecodeDataException(PngDecodeRefusal.ChunkDataTruncated, "truncated PNG chunk data")
                { Offset = offset, DeclaredLength = unsignedLength, AvailableBytes = png.Length - offset };

            ReadOnlySpan<byte> type = png.Slice(offset + 4, 4);
            ReadOnlySpan<byte> data = png.Slice(offset + 8, length);
            uint expectedCrc = Read32(png, offset + 8 + length);
            uint actualCrc = PngCrc.Compute(type, data);
            if (actualCrc != expectedCrc)
                throw new PngDecodeDataException(PngDecodeRefusal.ChunkCrcMismatch, "PNG chunk CRC mismatch")
                { ChunkType = TypeName(type), Offset = offset, ExpectedCrc = expectedCrc, ActualCrc = actualCrc };

            if (sawData && !IsType(type, "IDAT")) dataEnded = true;
            if (IsType(type, "IHDR"))
            {
                if (sawHeader || offset != Signature.Length)
                    throw new PngDecodeDataException(PngDecodeRefusal.HeaderOutOfOrder, "PNG IHDR must be the first and only header chunk")
                    { Offset = offset };
                header = ParseHeader(data, maxBytes, outputPixelBytes, maxDimension);
                sawHeader = true;
            }
            else if (IsType(type, "IDAT"))
            {
                if (!sawHeader || dataEnded || sawEnd)
                    throw new PngDecodeDataException(PngDecodeRefusal.DataOutOfOrder, "PNG IDAT chunks are out of order")
                    { ChunkType = TypeName(type), Offset = offset };
                ValidateCompressedAllocation(compressed.Length, data.Length, maxBytes);
                compressed.Write(data);
                sawData = true;
            }
            else if (IsType(type, "IEND"))
            {
                if (!sawHeader || !sawData || sawEnd || data.Length != 0)
                    throw new PngDecodeDataException(PngDecodeRefusal.EndChunkInvalid, "invalid PNG IEND chunk")
                    { Offset = offset, PayloadLength = data.Length, HeaderSeen = sawHeader, DataSeen = sawData };
                sawEnd = true;
            }
            else if (IsType(type, "PLTE"))
            {
                if (!sawHeader || sawPalette || sawTransparency || sawData || sawEnd)
                    throw new PngDecodeDataException(PngDecodeRefusal.PaletteOutOfOrder, "PNG PLTE chunk is out of order")
                    { Offset = offset };
                sawPalette = true;
                if (header.ColorType == 3) palette = PngPalette.Parse(data, header.BitDepth);
            }
            else if (IsType(type, "tRNS"))
            {
                if (!sawHeader || sawTransparency || sawData || sawEnd)
                    throw new PngDecodeDataException(PngDecodeRefusal.TransparencyOutOfOrder, "PNG tRNS chunk is out of order")
                    { Offset = offset };
                sawTransparency = true;
                if (header.ColorType == 3)
                {
                    if (palette is null)
                        throw new PngDecodeDataException(PngDecodeRefusal.PaletteTransparencyBeforePalette, "PNG tRNS must follow PLTE in a palette image")
                        { Offset = offset };
                    palette.SetTransparency(data);
                }
                else
                {
                    transparency = PngTransparency.Parse(
                        header.ColorType, header.BitDepth, header.Width, header.Height, data, maxBytes);
                }
            }
            else if ((type[0] & 0x20) == 0 && !IsType(type, "PLTE"))
            {
                throw new PngDecodeNotSupportedException(PngDecodeRefusal.CriticalChunkUnsupported, "unsupported critical PNG chunk " + TypeName(type))
                { ChunkType = TypeName(type) };
            }

            offset = (int)end;
            if (sawEnd)
            {
                if (offset != png.Length)
                    throw new PngDecodeDataException(PngDecodeRefusal.DataAfterEnd, "PNG contains data after IEND")
                    { Offset = offset, TrailingBytes = png.Length - offset };
                break;
            }
        }

        if (!sawEnd)
            throw new PngDecodeDataException(PngDecodeRefusal.EndChunkMissing, "PNG is missing IEND")
            { HeaderSeen = sawHeader, DataSeen = sawData };
        if (header.ColorType == 3 && palette is null)
            throw new PngDecodeDataException(PngDecodeRefusal.PaletteMissing, "PNG palette image is missing PLTE")
            { ColorType = header.ColorType };
        return DecodePayload(header, palette, transparency, compressed.ToArray());
    }

    private static Header ParseHeader(ReadOnlySpan<byte> data, int maxBytes, int outputPixelBytes, int maxDimension)
    {
        if (data.Length != 13)
            throw new PngDecodeDataException(PngDecodeRefusal.HeaderLengthMismatch, "PNG IHDR must contain 13 bytes")
            { ActualLength = data.Length, ExpectedLength = 13 };
        uint width = Read32(data, 0);
        uint height = Read32(data, 4);
        if (width == 0 || height == 0 || width > maxDimension || height > maxDimension)
            throw new PngDecodeDataException(PngDecodeRefusal.DimensionsInvalid, "PNG dimensions must be positive supported integers")
            { Width = width, Height = height };

        int bitDepth = data[8];
        int colorType = data[9];
        int channels = colorType switch
        {
            0 or 3 => 1,
            2 => 3,
            4 => 2,
            6 => 4,
            _ => throw new PngDecodeNotSupportedException(PngDecodeRefusal.ColorTypeUnsupported, $"PNG color type {colorType} is not supported")
            { ColorType = colorType },
        };
        bool supportedDepth = colorType switch
        {
            0 => bitDepth is 1 or 2 or 4 or 8 or 16,
            3 => bitDepth is 1 or 2 or 4 or 8,
            _ => bitDepth is 8 or 16,
        };
        if (!supportedDepth)
            throw new PngDecodeNotSupportedException(PngDecodeRefusal.BitDepthUnsupported, $"PNG bit depth {bitDepth} is not supported for color type {colorType}")
            { BitDepth = bitDepth, ColorType = colorType };
        if (data[10] != 0 || data[11] != 0)
            throw new PngDecodeNotSupportedException(PngDecodeRefusal.CompressionOrFilterMethodUnsupported, "unsupported PNG compression or filter method")
            { CompressionMethod = data[10], FilterMethod = data[11] };
        if (data[12] > 1)
            throw new PngDecodeNotSupportedException(PngDecodeRefusal.InterlaceUnsupported, $"PNG interlace method {data[12]} is not supported")
            { InterlaceMethod = data[12] };
        bool interlaced = data[12] == 1;

        int bitsPerPixel = channels * bitDepth;
        long pixels = (long)width * height;
        int rasterPixelBytes = Math.Max(1, bitsPerPixel / 8);
        int expandedPixelBytes = Math.Max(outputPixelBytes, colorType == 3 ? 4 : rasterPixelBytes);
        long raster = (long)Int128.Min((Int128)pixels * rasterPixelBytes, long.MaxValue);
        long expanded = (long)Int128.Min((Int128)pixels * expandedPixelBytes, long.MaxValue);
        long filtered = PngInterlace.FilteredLength((int)width, (int)height, bitsPerPixel, interlaced);
        if (expanded > maxBytes || filtered > maxBytes)
            throw new PngDecodeDataException(PngDecodeRefusal.DecodedAllocationCapExceeded, $"PNG decoded payload exceeds the {maxBytes}-byte allocation cap")
            { RasterBytes = raster, ExpandedBytes = expanded, FilteredBytes = filtered, MaximumBytes = maxBytes };
        return new Header((int)width, (int)height, colorType, channels, bitDepth, interlaced, (int)filtered);
    }

    private static PngImage DecodePayload(
        Header header, PngPalette? palette, PngTransparency? transparency, byte[] compressed)
    {
        var filtered = new byte[header.FilteredLength];
        using var input = new MemoryStream(compressed, writable: false);
        int read = 0;
        try
        {
            using var zlib = new ZLibStream(input, CompressionMode.Decompress);
            while (read < filtered.Length)
            {
                int count = zlib.Read(filtered, read, filtered.Length - read);
                if (count == 0) break;
                read += count;
            }
            bool hasTrailingData = read == filtered.Length && zlib.ReadByte() != -1;
            if (read != filtered.Length || hasTrailingData)
                throw new PngDecodeDataException(PngDecodeRefusal.DecodedLengthMismatch, "PNG decoded payload size does not match IHDR")
                { ExpectedLength = filtered.Length, ActualLength = read, HasTrailingData = hasTrailingData };
        }
        catch (InvalidDataException error)
        {
            throw new PngDecodeDataException(PngDecodeRefusal.CompressedStreamCorrupt, error.Message, error);
        }

        byte[] decoded = PngInterlace.Reconstruct(
            filtered, header.Width, header.Height, header.Channels * header.BitDepth, header.Interlaced);
        if (palette is not null)
            return new PngImage(header.Width, header.Height, palette.OutputChannels, 8, palette.Expand(decoded));
        if (header.BitDepth < 8)
            return PngLowDepthGrey.Expand(decoded, header.Width, header.Height, header.BitDepth, transparency);
        if (transparency is not { } transparent)
            return new PngImage(header.Width, header.Height, header.Channels, header.BitDepth, decoded);

        byte[] expanded = transparent.Expand(decoded, header.BitDepth);
        return new PngImage(header.Width, header.Height, transparent.OutputChannels, header.BitDepth, expanded);
    }

    // Injects only the accumulated-size fault, without allocating a cap-sized compressed stream.
    internal static void RejectCompressedAllocationForTests(long compressedBytes, int chunkBytes) =>
        ValidateCompressedAllocation(compressedBytes, chunkBytes, MaxDecodedBytes);

    private static void ValidateCompressedAllocation(long compressedBytes, int chunkBytes, int maxBytes)
    {
        long required = compressedBytes + chunkBytes;
        if (required > maxBytes)
            throw new PngDecodeDataException(PngDecodeRefusal.CompressedAllocationCapExceeded, "PNG compressed payload exceeds the allocation cap")
            { RequiredBytes = required, MaximumBytes = maxBytes };
    }

    private static bool IsType(ReadOnlySpan<byte> type, string expected) =>
        type[0] == expected[0] && type[1] == expected[1] && type[2] == expected[2] && type[3] == expected[3];

    private static string TypeName(ReadOnlySpan<byte> type) =>
        string.Create(4, type.ToArray(), static (chars, bytes) =>
        {
            for (int i = 0; i < 4; i++) chars[i] = (char)bytes[i];
        });

    private static uint Read32(ReadOnlySpan<byte> bytes, int offset) =>
        ((uint)bytes[offset] << 24) | ((uint)bytes[offset + 1] << 16) |
        ((uint)bytes[offset + 2] << 8) | bytes[offset + 3];

    private readonly record struct Header(
        int Width, int Height, int ColorType, int Channels, int BitDepth, bool Interlaced, int FilteredLength);
}
