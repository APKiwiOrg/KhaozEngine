using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using KhaozEngine.Imaging;
using KhaozEngine.Render2D;

namespace KhaozEngine.Tests.Render2D;

internal static class VisualImageFixtures
{
    internal const int Width = 3;
    internal const int Height = 2;

    internal static byte[] Sample() =>
    [
        255, 0, 0, 255, 0, 255, 0, 255, 0, 0, 255, 255,
        33, 20, 10, 128, 100, 50, 25, 200, 200, 100, 50, 0,
    ];

    internal static byte[] Encode(string format, bool bounded = false) => format switch
    {
        "png" when bounded => Png.Encode(Raster(96, 80), 96, 80),
        "png" => Png.Encode(Sample(), Width, Height),
        "png-realloc" => PngWithSplitImageData(),
        "png-expansion" => PngWithExtraInflatedData(),
        "png-bad-tail" => PrefixPng(cgbi: false),
        "png-truncated-idat" => PngWithTruncatedChunk("IDAT"u8),
        "png-truncated-ancillary" => PngWithTruncatedChunk("tEXt"u8),
        "png-missing-iend" => Encode("png")[..^12],
        "png-trailing-bytes" => [.. Encode("png"), .. new byte[512]],
        "png-cgbi" => PrefixPng(cgbi: true),
        "jpeg-padded" => JpegWithInsertedMarker(false),
        "jpeg-lossless-before-sof" => JpegWithInsertedMarker(true),
        "jpeg" => JpegWriter.Encode(Raster(96, 80), 96, 80, 90),
        "jpeg-tiny" => JpegWriter.Encode(Sample(), Width, Height, 90),
        "bmp" => Bmp(),
        "bmp-top-down" => Bmp(topDown: true),
        "bmp-top-down-bitfields" => Bmp(topDown: true, depth: 32, bitfields: true),
        "bmp-mixed-alpha" => Bmp(depth: 32),
        "bmp-top-down-mixed-alpha" => Bmp(topDown: true, depth: 32),
        "bmp-zero-alpha" => Bmp(depth: 32, alpha: 0),
        "bmp-uniform-alpha" => Bmp(depth: 32, alpha: 128),
        "gif" => Gif(),
        "hdr" => RleHdr(),
        "hdr-flat" => FlatHdr(),
        "hdr-flat-wide" => WideFlatHdr(),
        "psd" => Psd(),
        "tga" => Tga(),
        _ when Path.GetExtension(format) is ".png" or ".jpg" =>
            File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "image-decode", format)),
        _ => throw new ArgumentOutOfRangeException(nameof(format)),
    };

    private static byte[] PngWithSplitImageData()
    {
        const int dataOffset = 41;
        const int emptyBlocks = 900;
        byte[] png = Png.Encode(Sample(), Width, Height);
        int dataLength = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(dataOffset - 8));
        using var rebuilt = new MemoryStream();
        rebuilt.Write(png.AsSpan(0, dataOffset - 8));
        byte[] zlibStart = new byte[2 + emptyBlocks * 5];
        png.AsSpan(dataOffset, 2).CopyTo(zlibStart);
        // Non-final empty stored DEFLATE blocks grow the compressed stream without changing the raster.
        for (int i = 2; i < zlibStart.Length; i += 5)
            zlibStart.AsSpan(i + 3, 2).Fill(255);
        WriteImageData(rebuilt, zlibStart.AsSpan(0, 2002));
        WriteImageData(rebuilt, zlibStart.AsSpan(2002));
        WriteImageData(rebuilt, png.AsSpan(dataOffset + 2, dataLength - 2));
        rebuilt.Write(png.AsSpan(dataOffset + dataLength + 4));
        return rebuilt.ToArray();
    }

    private static byte[] PngWithExtraInflatedData()
    {
        const int dataOffset = 41;
        byte[] pixels = Sample();
        byte[] png = Png.Encode(pixels, Width, Height);
        int originalLength = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(dataOffset - 8));
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            for (int row = 0; row < Height; row++)
            {
                zlib.WriteByte(0);
                zlib.Write(pixels.AsSpan(row * Width * 4, Width * 4));
            }
            zlib.Write(new byte[4096]);
        }

        using var rebuilt = new MemoryStream();
        rebuilt.Write(png.AsSpan(0, dataOffset - 8));
        WriteImageData(rebuilt, compressed.ToArray());
        rebuilt.Write(png.AsSpan(dataOffset + originalLength + 4));
        return rebuilt.ToArray();
    }

    private static byte[] JpegWithInsertedMarker(bool frame)
    {
        byte[] jpeg = Encode("rgb444-progressive0.jpg");
        int offset = 4 + BinaryPrimitives.ReadUInt16BigEndian(jpeg.AsSpan(4));
        byte[] insertion = frame ? [255, 195, 0, 11, 8, 0, 1, 0, 1, 1, 1, 17, 0] : [0];
        return [.. jpeg.AsSpan(0, offset), .. insertion, .. jpeg.AsSpan(offset)];
    }

    private static byte[] PngWithTruncatedChunk(ReadOnlySpan<byte> chunk)
    {
        byte[] png = Encode("png");
        return [.. png.AsSpan(0, png.Length - 12), 0, 0, 0, 32, .. chunk, 0, 0, 0, 0];
    }

    private static byte[] PrefixPng(bool cgbi)
    {
        const int dataOffset = 41;
        byte[] pixels = Sample();
        byte[] png = Png.Encode(pixels, Width, Height);
        int originalLength = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(dataOffset - 8));
        const byte rowSize = Width * 4;
        const byte rawSize = (rowSize + 1) * Height;
        using var data = new MemoryStream();
        if (!cgbi)
            data.Write([0x78, 0x01]);
        data.Write([(byte)(cgbi ? 1 : 0), rawSize, 0, (byte)(255 - rawSize), 255]);
        for (int row = 0; row < Height; row++)
        {
            data.WriteByte(0);
            data.Write(pixels.AsSpan(row * rowSize, rowSize));
        }
        if (!cgbi)
            data.WriteByte(7);

        using var rebuilt = new MemoryStream();
        rebuilt.Write(png.AsSpan(0, 8));
        if (cgbi)
            WriteChunk(rebuilt, "CgBI"u8, []);
        rebuilt.Write(png.AsSpan(8, dataOffset - 16));
        WriteImageData(rebuilt, data.ToArray());
        rebuilt.Write(png.AsSpan(dataOffset + originalLength + 4));
        return rebuilt.ToArray();
    }

    private static void WriteImageData(Stream stream, ReadOnlySpan<byte> payload) => WriteChunk(stream, "IDAT"u8, payload);

    private static void WriteChunk(Stream stream, ReadOnlySpan<byte> kind, ReadOnlySpan<byte> payload)
    {
        Span<byte> word = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(word, payload.Length);
        stream.Write(word);
        stream.Write(kind);
        stream.Write(payload);
        uint crc = Crc32(Crc32(uint.MaxValue, kind), payload);
        BinaryPrimitives.WriteUInt32BigEndian(word, ~crc);
        stream.Write(word);
    }

    private static uint Crc32(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (byte value in data)
        {
            crc ^= value;
            for (int bit = 0; bit < 8; bit++)
                crc = (crc & 1) == 0 ? crc >> 1 : (crc >> 1) ^ 0xedb88320u;
        }
        return crc;
    }

    private static byte[] Raster(int width, int height)
    {
        byte[] sample = Sample();
        var rgba = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                sample.AsSpan(((y / 8 + x / 8) % (Width * Height)) * 4, 4)
                    .CopyTo(rgba.AsSpan((y * width + x) * 4, 4));
        return rgba;
    }

    private static byte[] Bmp(bool topDown = false, byte depth = 24, bool bitfields = false, byte? alpha = null)
    {
        int offset = bitfields ? 66 : 54;
        int bytesPerPixel = depth / 8;
        int stride = (Width * bytesPerPixel + 3) & ~3;
        byte[] bytes = new byte[offset + stride * Height];
        "BM"u8.CopyTo(bytes);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(2), bytes.Length);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(10), offset);
        bytes[14] = 40;
        bytes[18] = Width;
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(22), topDown ? -Height : Height);
        bytes[26] = 1;
        bytes[28] = depth;
        if (bitfields)
        {
            bytes[30] = 3;
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(54), 0x00ff0000);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(58), 0x0000ff00);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(62), 0x000000ff);
        }
        byte[] sample = Sample();
        for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
            {
                int source = (y * Width + x) * 4;
                int dest = offset + (topDown ? y : Height - 1 - y) * stride + x * bytesPerPixel;
                bytes[dest] = sample[source + 2];
                bytes[dest + 1] = sample[source + 1];
                bytes[dest + 2] = sample[source];
                if (depth == 32)
                    bytes[dest + 3] = alpha ?? sample[source + 3];
            }
        return bytes;
    }

    private static byte[] Tga()
    {
        const int offset = 18;
        byte[] bytes = new byte[offset + Width * Height * 4];
        bytes[2] = 2;
        bytes[12] = Width;
        bytes[14] = Height;
        bytes[16] = 32;
        bytes[17] = 0x28;
        byte[] sample = Sample();
        for (int i = 0; i < sample.Length; i += 4)
        {
            bytes[offset + i] = sample[i + 2];
            bytes[offset + i + 1] = sample[i + 1];
            bytes[offset + i + 2] = sample[i];
            bytes[offset + i + 3] = sample[i + 3];
        }
        return bytes;
    }

    private static byte[] Psd()
    {
        const int offset = 40;
        byte[] bytes = new byte[offset + Width * Height * 3];
        "8BPS"u8.CopyTo(bytes);
        bytes[5] = 1;
        bytes[13] = 3;
        bytes[17] = Height;
        bytes[21] = Width;
        bytes[23] = 8;
        bytes[25] = 3;
        byte[] sample = Sample();
        for (int channel = 0; channel < 3; channel++)
            for (int pixel = 0; pixel < Width * Height; pixel++)
                bytes[offset + channel * Width * Height + pixel] = sample[pixel * 4 + channel];
        return bytes;
    }

    private static byte[] RleHdr() =>
    [
        .. "#?RADIANCE\nFORMAT=32-bit_rle_rgbe\n\n-Y 2 +X 8\n"u8,
        2, 2, 0, 8, 136, 0, 136, 0, 136, 0, 136, 0,
        2, 2, 0, 8, 136, 255, 136, 255, 136, 255, 136, 136,
    ];

    private static byte[] FlatHdr() =>
    [
        .. "#?RADIANCE\nFORMAT=32-bit_rle_rgbe\n\n-Y 2 +X 3\n"u8,
        128, 0, 0, 129, 0, 128, 0, 129, 0, 0, 128, 129,
        80, 28, 1, 124, 10, 40, 90, 127, 10, 10, 10, 128,
    ];

    private static byte[] WideFlatHdr() =>
    [
        .. "#?RGBE\nFORMAT=32-bit_rle_rgbe\n\n-Y 2 +X 8\n"u8,
        .. new byte[8 * 2 * 4],
    ];

    private static byte[] Gif()
    {
        byte[] indices = [0, 1, 2, 2, 1, 3];
        var codes = new byte[5];
        ulong bits = 0;
        for (int i = 0; i < indices.Length; i++)
            bits |= (4ul | (ulong)indices[i] << 3) << (i * 6);
        bits |= 5ul << (indices.Length * 6);
        BinaryPrimitives.WriteUInt32LittleEndian(codes, (uint)bits);
        codes[4] = (byte)(bits >> 32);
        return
        [
            .. "GIF89a"u8, Width, 0, Height, 0, 0x81, 0, 0,
            255, 0, 0, 0, 255, 0, 0, 0, 255, 0, 0, 0,
            0x21, 0xf9, 4, 1, 0, 0, 3, 0,
            0x2c, 0, 0, 0, 0, Width, 0, Height, 0, 0,
            2, (byte)codes.Length, .. codes, 0, 0x3b,
        ];
    }
}
