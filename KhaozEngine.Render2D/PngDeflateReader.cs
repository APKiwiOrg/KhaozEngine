using System;
using static KhaozEngine.Render2D.ImageDecodeAdmission;

namespace KhaozEngine.Render2D;

internal ref struct PngDeflateReader(ReadOnlySpan<byte> encoded)
{
    private ReadOnlySpan<byte> chunks = encoded[PngChunks.SignatureLength..];
    private ReadOnlySpan<byte> payload;
    private uint bits;
    private int bitCount;

    internal int ReadBits(int count)
    {
        while (bitCount < count)
        {
            Refill();
            bits |= (uint)payload[0] << bitCount;
            payload = payload[1..];
            bitCount += 8;
        }

        int value = (int)(bits & ((1u << count) - 1));
        bits >>= count;
        bitCount -= count;
        return value;
    }

    internal int SkipStored()
    {
        bits = 0;
        bitCount = 0;
        int length = ReadBits(16);
        if ((length ^ ReadBits(16)) != 0xffff)
            throw Invalid("PNG has an invalid stored DEFLATE block.");

        int remaining = length;
        while (remaining != 0)
        {
            Refill();
            int take = Math.Min(remaining, payload.Length);
            payload = payload[take..];
            remaining -= take;
        }
        return length;
    }

    private void Refill()
    {
        while (payload.IsEmpty)
        {
            if (!PngChunks.TryRead(chunks, out uint type, out var data) || type == PngChunks.End)
                throw Invalid("PNG ends inside its DEFLATE data.");
            chunks = chunks[(data.Length + PngChunks.ChunkOverhead)..];
            if (type == PngChunks.ImageData)
                payload = data;
        }
    }
}
