using System;
using System.Buffers.Binary;
using System.Linq;
using System.Text;

namespace KhaozEngine.Tests.Render3D;

internal static class ThemeIconFontFixture
{
    internal const int Square = 0xe001;
    internal const int Triangle = 0xe002;
    internal const int Ring = 0xf0001;

    internal static byte[] Build()
    {
        byte[] square = Glyph([(110, 80), (110, 480), (510, 480), (510, 80)]);
        byte[] triangle = Glyph([(10, 20), (450, 600), (650, 20)]);
        byte[] ring = Glyph(
            [(210, -80), (30, 100), (30, 340), (210, 520), (450, 520), (630, 340), (630, 100), (450, -80)],
            [(250, 30), (410, 30), (520, 140), (520, 300), (410, 410), (250, 410), (140, 300), (140, 140)]);
        var head = new byte[54];
        Put32(head, 0, 0x10000);
        Put16(head, 18, 1_000);
        Put16(head, 50, 1);
        var lines = new byte[36];
        Put32(lines, 0, 0x10000);
        Put16(lines, 4, 800);
        Put16(lines, 6, -200);
        Put16(lines, 34, 4);
        var advances = new byte[16];
        for (int i = 0; i < 4; i++) Put16(advances, i * 4, 800);
        var offsets = new byte[20];
        Put32(offsets, 8, square.Length);
        Put32(offsets, 12, square.Length + triangle.Length);
        Put32(offsets, 16, square.Length + triangle.Length + ring.Length);
        var maxima = new byte[6];
        Put32(maxima, 0, 0x10000);
        Put16(maxima, 4, 4);
        return Font(
            ("cmap", CharacterMap()),
            ("glyf", [.. square, .. triangle, .. ring]),
            ("head", head), ("hhea", lines), ("hmtx", advances), ("loca", offsets), ("maxp", maxima));
    }

    private static byte[] CharacterMap()
    {
        var cmap = new byte[12 + 16 + 12 * 4];
        Put16(cmap, 2, 1);
        Put16(cmap, 4, 3);
        Put16(cmap, 6, 10);
        Put32(cmap, 8, 12);
        Put16(cmap, 12, 12);
        Put32(cmap, 16, cmap.Length - 12);
        Put32(cmap, 24, 4);
        Map(28, 'x', 1);
        Map(40, Square, 1);
        Map(52, Triangle, 2);
        Map(64, Ring, 3);
        return cmap;

        void Map(int offset, int scalar, int glyph)
        {
            Put32(cmap, offset, scalar);
            Put32(cmap, offset + 4, scalar);
            Put32(cmap, offset + 8, glyph);
        }
    }

    private static byte[] Glyph(params (short X, short Y)[][] contours)
    {
        var points = contours.SelectMany(contour => contour).ToArray();
        int flags = 12 + contours.Length * 2;
        var glyph = new byte[flags + points.Length * 5];
        Put16(glyph, 0, contours.Length);
        Put16(glyph, 2, points.Min(point => point.X));
        Put16(glyph, 4, points.Min(point => point.Y));
        Put16(glyph, 6, points.Max(point => point.X));
        Put16(glyph, 8, points.Max(point => point.Y));
        int end = -1;
        for (int i = 0; i < contours.Length; i++)
        {
            end += contours[i].Length;
            Put16(glyph, 10 + i * 2, end);
        }

        int x = 0, y = 0, deltaX = flags + points.Length, deltaY = deltaX + points.Length * 2;
        for (int i = 0; i < points.Length; i++)
        {
            glyph[flags + i] = 1;
            Put16(glyph, deltaX + i * 2, points[i].X - x);
            Put16(glyph, deltaY + i * 2, points[i].Y - y);
            (x, y) = points[i];
        }
        return glyph;
    }

    private static byte[] Font(params (string Name, byte[] Bytes)[] tables)
    {
        int offset = 12 + tables.Length * 16;
        var font = new byte[offset + tables.Sum(table => table.Bytes.Length)];
        Put32(font, 0, 0x10000);
        Put16(font, 4, tables.Length);
        for (int i = 0; i < tables.Length; i++)
        {
            (string name, byte[] bytes) = tables[i];
            int entry = 12 + i * 16;
            Encoding.ASCII.GetBytes(name, font.AsSpan(entry, 4));
            Put32(font, entry + 8, offset);
            Put32(font, entry + 12, bytes.Length);
            bytes.CopyTo(font, offset);
            offset += bytes.Length;
        }
        return font;
    }

    private static void Put16(byte[] bytes, int offset, int value) =>
        BinaryPrimitives.WriteInt16BigEndian(bytes.AsSpan(offset), checked((short)value));

    private static void Put32(byte[] bytes, int offset, int value) =>
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(offset), value);
}
