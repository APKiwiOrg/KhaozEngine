using System;
using System.Buffers.Binary;
using KhaozEngine.Render2D;

namespace KhaozEngine.Tests.Gui;

/// <summary>The bundled font with another map from letters to shapes.</summary>
internal static class MappedFont
{
    private const int TableEntries = 12, EntrySize = 16, ShapeOfSpace = 4, ShapeOfA = 37;

    /// <summary>Has one letter more, whose number needs more than 16 bits.</summary>
    internal static byte[] FarLetter() => Map([' ', '~', ShapeOfSpace, 0x1f600, 0x1f600, ShapeOfA]);

    /// <summary>Every letter shows the one after it, so words have another width.</summary>
    internal static byte[] Shifted() => Map([' ', '~', ShapeOfSpace + 1]);

    private static byte[] Map(int[] groups)
    {
        ReadOnlySpan<byte> font = DefaultFont.Bytes;
        int length = (font.Length + 3) / 4 * 4;
        // A table with one map: all of Unicode for Windows, in format 12. A group is the first and last letter and the first shape.
        int[] table = [1, 0x0003_000a, 12, 0x000c_0000, 16 + groups.Length * sizeof(int), 0, groups.Length / 3, .. groups];
        var bytes = new byte[length + table.Length * sizeof(int)];
        font.CopyTo(bytes);
        for (int i = 0; i < table.Length; i++) BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(length + i * sizeof(int)), table[i]);
        int entry = TableEntries;
        while (!font.Slice(entry, 4).SequenceEqual("cmap"u8)) entry += EntrySize;
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(entry + 8), length);
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(entry + 12), table.Length * sizeof(int));
        return bytes;
    }
}
