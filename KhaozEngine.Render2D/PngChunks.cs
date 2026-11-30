using System;
using System.Buffers.Binary;
using static KhaozEngine.Render2D.ImageDecodeAdmission;

namespace KhaozEngine.Render2D;

internal static class PngChunks
{
    internal const int SignatureLength = 8;
    internal const int ChunkOverhead = 12;
    internal const uint Header = 0x49484452;
    internal const uint ImageData = 0x49444154;
    internal const uint End = 0x49454e44;
    internal const uint Cgbi = 0x43674249;

    internal static bool Matches(ReadOnlySpan<byte> encoded)
    {
        ReadOnlySpan<byte> signature = [137, 80, 78, 71, 13, 10, 26, 10];
        return encoded.StartsWith(signature);
    }

    internal static bool TryRead(ReadOnlySpan<byte> chunks, out uint type, out ReadOnlySpan<byte> payload)
    {
        type = 0;
        payload = default;
        if (chunks.Length < ChunkOverhead)
            return false;
        uint length = BinaryPrimitives.ReadUInt32BigEndian(chunks);
        if (length > (uint)(chunks.Length - ChunkOverhead))
            return false;
        type = BinaryPrimitives.ReadUInt32BigEndian(chunks[4..]);
        payload = chunks.Slice(8, (int)length);
        return true;
    }

    internal static bool HasCgbi(ReadOnlySpan<byte> encoded)
    {
        if (!Matches(encoded))
            return false;

        var chunks = encoded[SignatureLength..];
        while (TryRead(chunks, out uint type, out var payload) && type != End)
        {
            if (type == Cgbi)
                return true;
            chunks = chunks[(payload.Length + ChunkOverhead)..];
        }
        return false;
    }
}

internal readonly record struct PngCompressedLayout(int EnvelopeBytes, long IdatBytes, long ManagedIdat,
    long ManagedTransfer, long ManagedAssembly)
{
    internal static PngCompressedLayout Measure(ReadOnlySpan<byte> chunks)
    {
        int inputBytes = PngChunks.SignatureLength + chunks.Length;
        long bytes = 0, capacity = 0, transfer = 0, peak = 0;
        bool cgbi = false;
        while (PngChunks.TryRead(chunks, out uint type, out var payload))
        {
            chunks = chunks[(payload.Length + PngChunks.ChunkOverhead)..];
            if (type == PngChunks.End)
            {
                if (cgbi)
                    throw UnsupportedCgbi();
                return new(inputBytes - chunks.Length, bytes, capacity, transfer, peak);
            }
            cgbi |= type == PngChunks.Cgbi;
            if (type != PngChunks.ImageData || payload.IsEmpty)
                continue;

            bytes += payload.Length;
            if (bytes > capacity)
            {
                long old = capacity == 0 ? 0 : Allocation(capacity);
                capacity = capacity == 0 ? Math.Max(4096, payload.Length) : Grow(capacity, bytes);
                peak = Math.Max(peak, old + Allocation(capacity) + TransferCost(transfer));
            }
            if (payload.Length > transfer)
            {
                long old = TransferCost(transfer);
                transfer = 2L * payload.Length;
                peak = Math.Max(peak, Allocation(capacity) + old + TransferCost(transfer));
            }
        }
        throw Invalid("PNG has an incomplete chunk or no IEND.");
    }

    internal static long Grow(long capacity, long required)
    {
        while (capacity < required)
            capacity = checked(2 * capacity);
        return capacity;
    }

    internal static long TransferCost(long bytes) => bytes == 0 ? 0 : Allocation(bytes);
}
