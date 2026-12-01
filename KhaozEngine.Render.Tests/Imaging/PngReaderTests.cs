using System;
using System.IO;
using System.IO.Compression;
using KhaozEngine.Imaging;
using Xunit;

namespace KhaozEngine.Tests.Imaging;

public class PngReaderTests
{
    internal static readonly byte[] Signature = { 0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a };

    [Fact]
    public void Writer_output_roundtrips_byte_for_byte()
    {
        byte[] rgba = { 1, 2, 3, 4, 250, 240, 230, 220 };

        PngImage image = PngReader.Decode(PngWriter.Encode(rgba, 2, 1));

        Assert.Equal(2, image.Width);
        Assert.Equal(1, image.Height);
        Assert.Equal(4, image.Channels);
        Assert.Equal(8, image.BitDepth);
        Assert.Equal(rgba, image.Bytes);
    }

    [Fact]
    public void Independent_sixteen_bit_greyscale_fixture_preserves_network_byte_order()
    {
        byte[] png = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAIAAAACEAAAAAAHTY67AAAAEklEQVR4nGNgYBQyYVh99v9/AAnYA77rxuqwAAAAAElFTkSuQmCC");

        PngImage image = PngReader.Decode(png);

        Assert.Equal(2, image.Width);
        Assert.Equal(2, image.Height);
        Assert.Equal(1, image.Channels);
        Assert.Equal(16, image.BitDepth);
        Assert.Equal(new byte[] { 0x00, 0x01, 0x12, 0x34, 0xab, 0xcd, 0xff, 0xff }, image.Bytes);
    }

    [Fact]
    public void Independent_sixteen_bit_rgb_fixture_uses_full_pixel_distance_for_sub_and_paeth()
    {
        // Generated with a standalone PNG encoder. Row 1 uses Sub and row 2 uses Paeth. The six-byte RGB16
        // pixel distance is load-bearing because a decoder using one byte or three channels reconstructs different
        // nonzero samples in both rows.
        byte[] png = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAIAAAACEAIAAACtREYwAAAAIklEQVR42mNkZBJQMHBgYeVg4eRm4eASEhCVYmHn4OEVBQAUfgF21mnYeQAAAABJRU5ErkJggg==");

        PngImage image = PngReader.Decode(png);

        Assert.Equal(2, image.Width);
        Assert.Equal(2, image.Height);
        Assert.Equal(3, image.Channels);
        Assert.Equal(16, image.BitDepth);
        Assert.Equal(new byte[]
        {
            0x01, 0x02, 0x10, 0x20, 0x30, 0x40, 0x05, 0x07, 0x18, 0x24, 0x39, 0x4b,
            0x09, 0x0c, 0x22, 0x30, 0x45, 0x5a, 0x0d, 0x13, 0x2a, 0x3c, 0x52, 0x6f,
        }, image.Bytes);
    }

    [Fact]
    public void Independent_greyscale_eight_bit_transparency_fixture_expands_to_ga()
    {
        byte[] png = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAIAAAABCAAAAADRSSBWAAAAAnRSTlMAKq0oBO4AAAALSURBVHicY9DSBgAAggBWGhDksAAAAABJRU5ErkJggg==");

        PngImage image = PngReader.Decode(png);

        Assert.Equal(2, image.Channels);
        Assert.Equal(8, image.BitDepth);
        Assert.Equal(new byte[] { 42, 0, 43, 255 }, image.Bytes);
    }

    [Fact]
    public void Independent_rgb_eight_bit_transparency_fixture_expands_to_rgba()
    {
        byte[] png = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAIAAAABCAIAAAB7QOjdAAAABnRSTlMAAQACAAPJS6v1AAAAD0lEQVR4nGNgZGJmZGIBAAAuAA7vvRSkAAAAAElFTkSuQmCC");

        PngImage image = PngReader.Decode(png);

        Assert.Equal(4, image.Channels);
        Assert.Equal(8, image.BitDepth);
        Assert.Equal(new byte[] { 1, 2, 3, 0, 1, 2, 4, 255 }, image.Bytes);
    }

    [Fact]
    public void Independent_greyscale_sixteen_bit_transparency_fixture_compares_the_full_sample()
    {
        byte[] png = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAIAAAABEAAAAACB2fwVAAAAAnRSTlMSNC/TSV4AAAANSURBVHicYxAyETIFAAFCAI47CDOaAAAAAElFTkSuQmCC");

        PngImage image = PngReader.Decode(png);

        Assert.Equal(2, image.Channels);
        Assert.Equal(16, image.BitDepth);
        Assert.Equal(new byte[] { 0x12, 0x34, 0x00, 0x00, 0x12, 0x35, 0xff, 0xff }, image.Bytes);
    }

    [Fact]
    public void Independent_rgb_sixteen_bit_transparency_fixture_compares_the_full_pixel()
    {
        byte[] png = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAIAAAABEAIAAAAr0DSeAAAABnRSTlMBAhAgMEAe9OFIAAAAEUlEQVR4nGNgZBJQMHAAk44ABoABSKApBfsAAAAASUVORK5CYII=");

        PngImage image = PngReader.Decode(png);

        Assert.Equal(4, image.Channels);
        Assert.Equal(16, image.BitDepth);
        Assert.Equal(new byte[]
        {
            0x01, 0x02, 0x10, 0x20, 0x30, 0x40, 0x00, 0x00,
            0x01, 0x02, 0x10, 0x20, 0x30, 0x41, 0xff, 0xff,
        }, image.Bytes);
    }

    [Theory]
    [InlineData(0, PngDecodeRefusal.TransparencyOutOfOrder)]
    [InlineData(1, PngDecodeRefusal.PaletteOutOfOrder)]
    [InlineData(2, PngDecodeRefusal.TransparencyOutOfOrder)]
    [InlineData(3, PngDecodeRefusal.TransparencyLengthMismatch)]
    [InlineData(4, PngDecodeRefusal.TransparencyLengthMismatch)]
    [InlineData(5, PngDecodeRefusal.TransparencyWithAlphaColorType)]
    [InlineData(6, PngDecodeRefusal.TransparencyWithAlphaColorType)]
    public void Transparency_chunk_order_size_and_color_type_are_validated(int fault, PngDecodeRefusal reason)
    {
        byte[] ihdr = Chunk("IHDR", Header(1, 1, 8, 0, 0));
        byte[] data = Chunk("IDAT", Compress(new byte[] { 0, 42 }));
        byte[] transparency = Chunk("tRNS", new byte[] { 0, 42 });
        byte[] end = Chunk("IEND", Array.Empty<byte>());
        byte[] palette = Chunk("PLTE", new byte[] { 0, 0, 0 });
        byte[] png = fault switch
        {
            0 => Join(Signature, ihdr, data, transparency, end),
            1 => Join(Signature, ihdr, transparency, palette, data, end),
            2 => Join(Signature, ihdr, transparency, transparency, data, end),
            3 => Join(Signature, ihdr, Chunk("tRNS", new byte[] { 42 }), data, end),
            4 => Join(Signature, Chunk("IHDR", Header(1, 1, 8, 2, 0)), transparency,
                Chunk("IDAT", Compress(new byte[] { 0, 1, 2, 3 })), end),
            _ => Join(Signature, Chunk("IHDR", Header(1, 1, 8, fault == 5 ? (byte)4 : (byte)6, 0)),
                transparency, Chunk("IDAT", Compress(new byte[fault == 5 ? 3 : 5])), end),
        };
        byte[] control = fault switch
        {
            1 => Join(Signature, ihdr, palette, transparency, data, end),
            4 => Join(Signature, Chunk("IHDR", Header(1, 1, 8, 2, 0)),
                Chunk("tRNS", new byte[] { 0, 1, 0, 2, 0, 3 }),
                Chunk("IDAT", Compress(new byte[] { 0, 1, 2, 3 })), end),
            5 or 6 => BuildPng(1, 1, 8, fault == 5 ? (byte)4 : (byte)6, 0,
                new byte[fault == 5 ? 3 : 5]),
            _ => Join(Signature, ihdr, transparency, data, end),
        };
        Assert.Equal(1, PngReader.Decode(control).Width);

        PngDecodeDataException error = Assert.Throws<PngDecodeDataException>(() => PngReader.Decode(png));

        Assert.Equal(reason, error.Reason);
        if (fault <= 2) Assert.Equal(fault == 0 ? 33 + data.Length : 47, error.Offset);
        if (fault is 3 or 4)
        {
            Assert.Equal(fault == 3 ? 1 : 2, error.ActualLength);
            Assert.Equal(fault == 3 ? 2 : 6, error.ExpectedLength);
            Assert.Equal(fault == 3 ? 0 : 2, error.ColorType);
        }
        if (fault >= 5) Assert.Equal(fault == 5 ? 4 : 6, error.ColorType);
    }

    [Fact]
    public void Transparency_expansion_is_rejected_when_output_would_exceed_the_allocation_cap()
    {
        byte[] png = Join(Signature, Chunk("IHDR", Header(140_000_000, 1, 8, 0, 0)),
            Chunk("tRNS", new byte[] { 0, 42 }), Chunk("IEND", Array.Empty<byte>()));

        PngDecodeDataException error = Assert.Throws<PngDecodeDataException>(() => PngReader.Decode(png));

        Assert.Equal(PngDecodeRefusal.TransparencyAllocationCapExceeded, error.Reason);
        Assert.Equal(280_000_000L, error.RequiredBytes);
        Assert.Equal(PngReader.MaxDecodedBytes, error.MaximumBytes);
        Assert.Equal(140_000_000u, error.Width);
        Assert.Equal(1u, error.Height);
        Assert.Equal(2, error.OutputChannels);
    }

    [Theory]
    [InlineData(0, 10, 20, 0, 30, 50)]
    [InlineData(1, 10, 10, 1, 30, 20)]
    [InlineData(2, 10, 20, 2, 20, 30)]
    [InlineData(3, 10, 15, 3, 25, 25)]
    [InlineData(4, 10, 10, 4, 20, 20)]
    public void Every_filter_reconstructs_the_same_pixels(
        byte firstFilter, byte firstA, byte firstB, byte secondFilter, byte secondA, byte secondB)
    {
        byte[] filtered = { firstFilter, firstA, firstB, secondFilter, secondA, secondB };

        PngImage image = PngReader.Decode(BuildPng(2, 2, 8, 0, 0, filtered));

        Assert.Equal(new byte[] { 10, 20, 30, 50 }, image.Bytes);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(4, 2)]
    [InlineData(2, 3)]
    [InlineData(6, 4)]
    public void Supported_color_types_report_their_channel_count(byte colorType, int channels)
    {
        byte[] row = new byte[1 + channels];

        PngImage image = PngReader.Decode(BuildPng(1, 1, 8, colorType, 0, row));

        Assert.Equal(channels, image.Channels);
    }

    [Theory]
    [InlineData(false, PngDecodeRefusal.ChunkCrcMismatch)]
    [InlineData(true, PngDecodeRefusal.ChunkHeaderTruncated)]
    public void Bad_crc_and_truncated_chunks_are_rejected(bool truncate, PngDecodeRefusal reason)
    {
        byte[] png = BuildPng(1, 1, 8, 0, 0, new byte[] { 0, 42 });
        Assert.Equal(new byte[] { 42 }, PngReader.Decode(png).Bytes);
        if (truncate) Array.Resize(ref png, png.Length - 3);
        else png[29] ^= 1;

        PngDecodeDataException error = Assert.Throws<PngDecodeDataException>(() => PngReader.Decode(png));

        Assert.Equal(reason, error.Reason);
        if (truncate)
        {
            Assert.Equal(png.Length - 9, error.Offset);
            Assert.Equal(9, error.AvailableBytes);
        }
        else
        {
            Assert.Equal("IHDR", error.ChunkType);
            Assert.Equal(8, error.Offset);
            Assert.Equal(0x3b7e9b55u, error.ExpectedCrc);
            Assert.Equal(0x3a7e9b55u, error.ActualCrc);
        }
    }

    [Theory]
    [InlineData(0, PngDecodeRefusal.DecodedLengthMismatch)]
    [InlineData(1, PngDecodeRefusal.DecodedLengthMismatch)]
    [InlineData(2, PngDecodeRefusal.DataOutOfOrder)]
    public void Invalid_chunk_order_and_wrong_payload_size_are_rejected(int fault, PngDecodeRefusal reason)
    {
        byte[] png = fault switch
        {
            0 => BuildPng(1, 1, 8, 0, 0, new byte[] { 0 }),
            1 => BuildPng(1, 1, 8, 0, 0, new byte[] { 0, 1, 2 }),
            _ => Join(Signature, Chunk("IDAT", Compress(new byte[] { 0, 1 })),
                Chunk("IHDR", Header(1, 1, 8, 0, 0)), Chunk("IEND", Array.Empty<byte>())),
        };
        Assert.Equal(new byte[] { 1 }, PngReader.Decode(BuildPng(1, 1, 8, 0, 0, new byte[] { 0, 1 })).Bytes);

        PngDecodeDataException error = Assert.Throws<PngDecodeDataException>(() => PngReader.Decode(png));

        Assert.Equal(reason, error.Reason);
        if (fault < 2)
        {
            Assert.Equal(2, error.ExpectedLength);
            Assert.Equal(fault == 0 ? 1 : 2, error.ActualLength);
            Assert.Equal(fault == 1, error.HasTrailingData);
        }
        else
        {
            Assert.Equal("IDAT", error.ChunkType);
            Assert.Equal(8, error.Offset);
        }
    }

    [Theory]
    [InlineData(100_000, 100_000, 80_000_000_000L, 80_000_100_000L)]
    [InlineData(int.MaxValue, int.MaxValue, long.MaxValue, long.MaxValue)]
    public void Oversized_decodes_are_rejected_before_allocation(int width, int height, long rasterBytes, long filteredBytes)
    {
        byte[] huge = Join(Signature, Chunk("IHDR", Header(width, height, 16, 6, 0)), Chunk("IEND", Array.Empty<byte>()));

        PngDecodeDataException error = Assert.Throws<PngDecodeDataException>(() => PngReader.Decode(huge));

        Assert.Equal(PngDecodeRefusal.DecodedAllocationCapExceeded, error.Reason);
        Assert.Equal(rasterBytes, error.RasterBytes);
        Assert.Equal(rasterBytes, error.ExpandedBytes);
        Assert.Equal(filteredBytes, error.FilteredBytes);
        Assert.Equal(PngReader.MaxDecodedBytes, error.MaximumBytes);
    }

    internal static byte[] BuildPng(int width, int height, byte depth, byte color, byte interlace, byte[] filtered) =>
        Join(Signature, Chunk("IHDR", Header(width, height, depth, color, interlace)),
            Chunk("IDAT", Compress(filtered)), Chunk("IEND", Array.Empty<byte>()));

    internal static byte[] Header(int width, int height, byte depth, byte color, byte interlace)
    {
        var bytes = new byte[13];
        Write32(bytes, 0, (uint)width);
        Write32(bytes, 4, (uint)height);
        bytes[8] = depth;
        bytes[9] = color;
        bytes[12] = interlace;
        return bytes;
    }

    internal static byte[] Compress(byte[] raw)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.SmallestSize, leaveOpen: true)) zlib.Write(raw);
        return output.ToArray();
    }

    internal static byte[] Chunk(string type, byte[] data)
    {
        byte[] bytes = new byte[12 + data.Length];
        Write32(bytes, 0, (uint)data.Length);
        for (int i = 0; i < 4; i++) bytes[4 + i] = (byte)type[i];
        data.CopyTo(bytes, 8);
        Write32(bytes, 8 + data.Length, Crc(bytes.AsSpan(4, 4 + data.Length)));
        return bytes;
    }

    internal static byte[] Join(params byte[][] parts)
    {
        using var output = new MemoryStream();
        foreach (byte[] part in parts) output.Write(part);
        return output.ToArray();
    }

    private static void Write32(byte[] bytes, int offset, uint value)
    {
        bytes[offset] = (byte)(value >> 24);
        bytes[offset + 1] = (byte)(value >> 16);
        bytes[offset + 2] = (byte)(value >> 8);
        bytes[offset + 3] = (byte)value;
    }

    private static uint Crc(ReadOnlySpan<byte> bytes)
    {
        uint crc = 0xffffffff;
        foreach (byte value in bytes)
        {
            crc ^= value;
            for (int bit = 0; bit < 8; bit++) crc = (crc & 1) != 0 ? 0xedb88320 ^ (crc >> 1) : crc >> 1;
        }
        return crc ^ 0xffffffff;
    }
}
