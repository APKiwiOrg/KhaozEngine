using System;
using System.Buffers.Binary;
using System.IO;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Render3D;

internal static class GltfJsonContainer
{
    internal static ReadOnlyMemory<byte> ForPath(ReadOnlyMemory<byte> model, string path)
    {
        const uint glbMagic = 0x46546c67;
        const uint jsonChunk = 0x4e4f534a;
        const int headerBytes = 20;
        if (!Path.GetExtension(path).Equals(".gltf", StringComparison.OrdinalIgnoreCase)) return model;
        ReadOnlySpan<byte> text = model.Span;
        if (text.Length >= 4 && BinaryPrimitives.ReadUInt32LittleEndian(text) == glbMagic) return model;
        if (text.StartsWith("\uFEFF"u8)) text = text[3..];

        // The native entry reads GLB, so package a standalone JSON document in a single chunk.
        int padded = (text.Length + 3) & ~3;
        int size = headerBytes + padded;
        if (size > KHAOZ_GLTF_MAX_FILE_BYTES)
            throw NativeGltfRefusals.Limit(path, (uint)size, KHAOZ_GLTF_MAX_FILE_BYTES);
        var bytes = GC.AllocateUninitializedArray<byte>(size);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, glbMagic);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), 2);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8), (uint)size);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(12), (uint)padded);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(16), jsonChunk);
        text.CopyTo(bytes.AsSpan(headerBytes));
        bytes.AsSpan(headerBytes + text.Length).Fill((byte)' ');
        return bytes;
    }
}
