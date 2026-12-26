using System;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace KhaozEngine.TileWorld;

/// <summary>Base64 of little-endian element bytes, the on-disk form of every dense layer.</summary>
internal static class TileLayerCodec
{
    // The native library has no big-endian build, so the bytes of a layer are the bytes of the file.
    /// <summary>Encodes a layer of a region, null for one that is not authored.</summary>
    public static string? Encode<T>(TileLayer<T>? layer) where T : unmanaged, IEquatable<T>
    {
        if (layer is null) return null;
        using var read = layer.Read();
        return Convert.ToBase64String(MemoryMarshal.AsBytes(read.Values));
    }

    /// <summary>Decodes a layer of a region, carrying its layer, source and plane on a refusal.</summary>
    public static TileLayer<T> Decode<T>(string b64, int expectedCount, string layerName, string? sourceName, int? plane)
        where T : unmanaged, IEquatable<T> =>
        new(MemoryMarshal.Cast<byte, T>(Bytes(b64, expectedCount * Unsafe.SizeOf<T>(), layerName, sourceName, plane)));

    /// <summary>Encodes a height layer.</summary>
    public static string Encode(ReadOnlySpan<short> values)
    {
        byte[] bytes = new byte[values.Length * 2];
        for (int i = 0; i < values.Length; i++) BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(i * 2), values[i]);
        return Convert.ToBase64String(bytes);
    }

    /// <summary>Encodes a material-id layer.</summary>
    public static string Encode(ReadOnlySpan<ushort> values)
    {
        byte[] bytes = new byte[values.Length * 2];
        for (int i = 0; i < values.Length; i++) BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(i * 2), values[i]);
        return Convert.ToBase64String(bytes);
    }

    /// <summary>Encodes a byte layer (shape, rotation, settings).</summary>
    public static string Encode(ReadOnlySpan<byte> values) => Convert.ToBase64String(values);

    /// <summary>Decodes a height layer, carrying its layer, source and plane on a refusal.</summary>
    public static short[] DecodeShorts(string b64, int expectedCount, string layerName, string? sourceName = null, int? plane = null)
    {
        byte[] bytes = Bytes(b64, expectedCount * 2, layerName, sourceName, plane);
        var v = new short[expectedCount];
        for (int i = 0; i < expectedCount; i++) v[i] = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(i * 2));
        return v;
    }

    /// <summary>Decodes a material-id layer, carrying its layer, source and plane on a refusal.</summary>
    public static ushort[] DecodeUShorts(string b64, int expectedCount, string layerName, string? sourceName = null, int? plane = null)
    {
        byte[] bytes = Bytes(b64, expectedCount * 2, layerName, sourceName, plane);
        var v = new ushort[expectedCount];
        for (int i = 0; i < expectedCount; i++) v[i] = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(i * 2));
        return v;
    }

    /// <summary>Decodes a byte layer, carrying its layer, source and plane on a refusal.</summary>
    public static byte[] DecodeBytes(string b64, int expectedCount, string layerName, string? sourceName = null, int? plane = null) =>
        Bytes(b64, expectedCount, layerName, sourceName, plane);

    static byte[] Bytes(string b64, int expectedBytes, string layerName, string? sourceName, int? plane)
    {
        string what = sourceName is null ? layerName : $"{sourceName} plane {plane} {layerName}";
        byte[] bytes;
        try { bytes = Convert.FromBase64String(b64); }
        catch (FormatException ex)
        {
            throw new TileWorldException(TileWorldRefusal.LayerBase64Malformed, $"{what}: layer is not valid base64", ex)
            { SourceName = sourceName, Plane = plane, LayerName = layerName };
        }
        if (bytes.Length != expectedBytes)
            throw new TileWorldException(TileWorldRefusal.LayerByteCountMismatch, $"{what}: layer has {bytes.Length} bytes, expected {expectedBytes}")
            { SourceName = sourceName, Plane = plane, LayerName = layerName, ActualByteCount = bytes.Length, ExpectedByteCount = expectedBytes };
        return bytes;
    }
}
