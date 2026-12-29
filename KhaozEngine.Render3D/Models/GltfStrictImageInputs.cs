using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text.Json;

namespace KhaozEngine.Render3D;

internal sealed class GltfStrictImageInputs
{
    internal readonly record struct Range(int Buffer, int Offset, int Length);
    internal readonly record struct View(Range Range, int Stride);
    internal readonly record struct Image(Range Range, ReadOnlyMemory<byte> Bytes);

    readonly GltfStrictTables tables;
    readonly Image[] images;
    readonly int?[] selection;
    readonly HashSet<Range> charged = new();
    long encoded;

    internal GltfStrictImageInputs(GltfStrictTables tables, ReadOnlyMemory<byte> binary)
    {
        this.tables = tables;
        var buffers = new ReadOnlyMemory<byte>[tables.Buffers.Length];
        for (int i = 0; i < buffers.Length; i++)
        {
            var row = tables.Buffers[i];
            int length = row.GetProperty("byteLength").GetInt32();
            var bytes = row.TryGetProperty("uri", out var uri) ? DataUri(uri)
                : i == 0 ? binary : throw GltfDecodeAdmission.Invalid("Only the first buffer can use the GLB binary chunk.");
            if ((uint)length > (uint)bytes.Length)
                throw GltfDecodeAdmission.Invalid("Buffer exceeds its verified bytes.");
            buffers[i] = bytes[..length];
        }
        Views = new View[tables.Views.Length];
        for (int i = 0; i < Views.Length; i++)
        {
            var row = tables.Views[i];
            int buffer = GltfStrictTables.Index(row.GetProperty("buffer").GetInt32(), buffers.Length);
            int offset = GltfDecodeAdmission.Int(row, "byteOffset", 0);
            int length = row.GetProperty("byteLength").GetInt32();
            if (length < 0 || offset < 0 || (long)offset + length > buffers[buffer].Length)
                throw GltfDecodeAdmission.Invalid("Buffer view exceeds its buffer.");
            int stride = 0;
            if (row.TryGetProperty("byteStride", out var statedStride))
            {
                stride = statedStride.GetInt32();
                if (stride <= 0) throw GltfDecodeAdmission.Invalid("Buffer view stride must be positive when supplied.");
            }
            Views[i] = new(new(buffer, offset, length), stride);
        }
        images = new Image[tables.Images.Length];
        for (int i = 0; i < images.Length; i++)
        {
            var row = tables.Images[i];
            int view = GltfStrictTables.OptionalIndex(row, "bufferView", Views.Length);
            if (row.TryGetProperty("uri", out var uri))
            {
                var bytes = DataUri(uri);
                images[i] = new(new(~i, 0, bytes.Length), bytes);
            }
            else if (view >= 0)
            {
                var range = Views[view].Range;
                images[i] = new(range, buffers[range.Buffer].Slice(range.Offset, range.Length));
            }
        }
        selection = new int?[tables.Textures.Length];
    }

    internal View[] Views { get; }

    internal Image At(int index)
    {
        var image = images[index];
        if (charged.Add(image.Range))
        {
            encoded += image.Bytes.Length;
            if (encoded > GltfLoadImages.MaxBytes)
                throw GltfDecodeAdmission.Refused("MaxEncodedImageBytes", encoded, GltfLoadImages.MaxBytes);
        }
        return image;
    }

    internal int Select(int texture)
    {
        if (selection[texture] is { } known) return known;
        var row = tables.Textures[texture];
        int core = GltfStrictTables.OptionalIndex(row, "source", images.Length);
        int picked = core;
        if (row.TryGetProperty("extensions", out var extensions))
        {
            int dds = Override(extensions, "MSFT_texture_dds");
            int webp = Override(extensions, "EXT_texture_webp");
            int ktx2 = Override(extensions, "KHR_texture_basisu");
            int alternate = dds >= 0 ? dds : webp >= 0 ? webp : ktx2;
            if (alternate >= 0 && (PngOrJpeg(images[alternate].Bytes.Span) ||
                core < 0 || !HoldsImage(images[core].Bytes.Span)))
                picked = alternate;
            if (alternate >= 0 && !PngOrJpeg(images[picked].Bytes.Span))
                throw new GltfDecodeRefusal(GltfDecodeStatus.Unsupported, "Strict decoding requires PNG or JPEG images.");
        }
        selection[texture] = picked;
        return picked;
    }

    int Override(JsonElement extensions, string name) => extensions.TryGetProperty(name, out var extension)
        ? GltfStrictTables.OptionalIndex(extension, "source", images.Length) : -1;

    static bool PngOrJpeg(ReadOnlySpan<byte> bytes) =>
        (bytes.Length >= 4 && bytes[0] == 0x89 && bytes[1..].StartsWith("PNG"u8)) || (bytes.Length >= 2 && bytes[0] == 0xff && bytes[1] == 0xd8);

    // Matches the native material reader's signature and KTX2 header checks.
    static bool HoldsImage(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 12) return false;
        if (PngOrJpeg(bytes) || bytes.StartsWith("DDS "u8) ||
            (bytes.StartsWith("RIFF"u8) && bytes[8..].StartsWith("WEBP"u8))) return true;
        ReadOnlySpan<byte> signature = [0xab, 0x4b, 0x54, 0x58, 0x20, 0x32, 0x30, 0xbb, 0x0d, 0x0a, 0x1a, 0x0a];
        return bytes.Length >= 48 && bytes.StartsWith(signature) && Block(bytes[20..]) && Block(bytes[24..]) &&
            BinaryPrimitives.ReadInt32LittleEndian(bytes[28..]) == 0 &&
            BinaryPrimitives.ReadInt32LittleEndian(bytes[44..]) < 3;

        static bool Block(ReadOnlySpan<byte> value) =>
            (BinaryPrimitives.ReadUInt32LittleEndian(value) & 0x80000003) == 0;
    }

    static ReadOnlyMemory<byte> DataUri(JsonElement element)
    {
        string uri = element.GetString() ?? throw GltfDecodeAdmission.Invalid("An embedded resource URI is null.");
        if (!uri.StartsWith("data:", StringComparison.Ordinal))
            throw new GltfDecodeRefusal(GltfDecodeStatus.Unsupported, "External glTF resources are not verified.");
        int comma = uri.IndexOf(',');
        if (comma < 0 || !uri.AsSpan(0, comma).EndsWith(";base64", StringComparison.Ordinal))
            throw new GltfDecodeRefusal(GltfDecodeStatus.Unsupported, "Only base64 embedded resources are supported.");
        return Convert.FromBase64String(uri[(comma + 1)..]);
    }
}
