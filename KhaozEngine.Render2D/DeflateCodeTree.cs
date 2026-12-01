using System;
using static KhaozEngine.Render2D.ImageDecodeAdmission;

namespace KhaozEngine.Render2D;

internal readonly ref struct DeflateCodeTree(Span<ushort> counts, Span<ushort> symbols)
{
    private readonly Span<ushort> symbolCounts = counts;
    private readonly Span<ushort> orderedSymbols = symbols;

    internal void Build(scoped ReadOnlySpan<byte> lengths)
    {
        symbolCounts.Clear();
        foreach (byte length in lengths)
            symbolCounts[length]++;
        symbolCounts[0] = 0;
        Span<ushort> offsets = stackalloc ushort[16];
        offsets[0] = 0;
        int available = 1;
        for (int length = 1; length < symbolCounts.Length; length++)
        {
            available = 2 * available - symbolCounts[length];
            if (available < 0)
                throw Invalid("PNG has oversubscribed DEFLATE codes.");
            offsets[length] = (ushort)(offsets[length - 1] + symbolCounts[length - 1]);
        }

        for (int symbol = 0; symbol < lengths.Length; symbol++)
        {
            int length = lengths[symbol];
            if (length != 0)
                orderedSymbols[offsets[length]++] = (ushort)symbol;
        }
    }

    internal static int Read(scoped DeflateCodeTree tree, scoped ref PngDeflateReader reader)
    {
        int code = 0, first = 0, index = 0;
        var symbolCounts = tree.symbolCounts;
        for (int length = 1; length < symbolCounts.Length; length++)
        {
            code = 2 * code + reader.ReadBits(1);
            int offset = code - first;
            if ((uint)offset < symbolCounts[length])
                return tree.orderedSymbols[index + offset];
            index += symbolCounts[length];
            first = 2 * (first + symbolCounts[length]);
        }
        throw Invalid("PNG has an invalid DEFLATE code.");
    }
}
