using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Numerics;
using System.Text;

namespace KhaozEngine.Tests.Render3D;

/// <summary>Reads the outlines of a TrueType file for a reference that shares no code with the renderer.</summary>
internal sealed class FontOutlines
{
    const int LinesPerCurve = 64;

    readonly byte[] _file;
    readonly Dictionary<string, int> _tables = [];

    internal FontOutlines(byte[] file)
    {
        _file = file;
        for (int entry = 12; entry < 12 + U16(4) * 16; entry += 16)
            _tables[Encoding.ASCII.GetString(file, entry, 4)] = (int)U32(entry + 8);
        Ascent = I16(_tables["hhea"] + 4);
        Descent = I16(_tables["hhea"] + 6);
    }

    internal int Ascent { get; }
    internal int Descent { get; }

    internal int Letter(char character)
    {
        int map = _tables["cmap"];
        int start = map + (int)U32(map + 8);
        Assume(U16(start) == 4);
        int doubled = U16(start + 6);
        int at = start + 14;
        while (U16(at) < character) at += 2;
        int first = U16(at + doubled + 2);
        int delta = U16(at + 2 * doubled + 2);
        int offsetAt = at + 3 * doubled + 2;
        int offset = U16(offsetAt);
        if (first > character) return 0;
        return (offset == 0 ? character + delta : U16(offsetAt + offset + 2 * (character - first)) + delta) & 0xffff;
    }

    internal int Advance(int letter) =>
        U16(_tables["hmtx"] + 4 * Math.Min(letter, U16(_tables["hhea"] + 34) - 1));

    /// <summary>The closed contours as short lines, in font units with the vertical axis upwards.</summary>
    internal List<(Vector2 From, Vector2 To)> Lines(int letter)
    {
        var lines = new List<(Vector2, Vector2)>();
        Read(letter, Vector2.Zero, lines);
        return lines;
    }

    void Read(int letter, Vector2 move, List<(Vector2, Vector2)> lines)
    {
        bool wide = U16(_tables["head"] + 50) != 0;
        int offsets = _tables["loca"];
        int start = wide ? (int)U32(offsets + 4 * letter) : 2 * U16(offsets + 2 * letter);
        int end = wide ? (int)U32(offsets + 4 * letter + 4) : 2 * U16(offsets + 2 * letter + 2);
        if (start == end) return;
        int at = _tables["glyf"] + start;
        int contours = I16(at);
        if (contours < 0)
            ReadParts(at + 10, move, lines);
        else
            ReadContours(at + 10, contours, move, lines);
    }

    void ReadParts(int at, Vector2 move, List<(Vector2, Vector2)> lines)
    {
        const int words = 1, offsets = 2, scaled = 8 | 64 | 128, more = 32;
        int flags;
        do
        {
            flags = U16(at);
            Assume((flags & offsets) != 0 && (flags & scaled) == 0);
            int part = U16(at + 2);
            bool wide = (flags & words) != 0;
            var place = wide ? new Vector2(I16(at + 4), I16(at + 6)) : new Vector2((sbyte)_file[at + 4], (sbyte)_file[at + 5]);
            Read(part, move + place, lines);
            at += wide ? 8 : 6;
        }
        while ((flags & more) != 0);
    }

    void ReadContours(int at, int contours, Vector2 move, List<(Vector2, Vector2)> lines)
    {
        const int onCurve = 1, repeat = 8;
        int points = U16(at + 2 * contours - 2) + 1;
        int read = at + 2 * contours;
        read += 2 + U16(read);
        var flags = new byte[points];
        for (int index = 0; index < points;)
        {
            byte flag = _file[read++];
            int count = (flag & repeat) != 0 ? _file[read++] + 1 : 1;
            flags.AsSpan(index, count).Fill(flag);
            index += count;
        }
        float[] x = Coordinates(flags, ref read, 2, 16);
        float[] y = Coordinates(flags, ref read, 4, 32);

        int first = 0;
        for (int contour = 0; contour < contours; contour++)
        {
            int last = U16(at + 2 * contour);
            var closed = new List<(Vector2 Place, bool On)>();
            for (int index = first; index <= last; index++)
            {
                var place = move + new Vector2(x[index], y[index]);
                bool on = (flags[index] & onCurve) != 0;
                if (closed.Count > 0 && !on && !closed[^1].On)
                    closed.Add(((closed[^1].Place + place) / 2, true));
                closed.Add((place, on));
            }
            Assume(closed[0].On);
            if (!closed[^1].On) closed.Add(closed[0]);
            Trace(closed, lines);
            first = last + 1;
        }
    }

    static void Trace(List<(Vector2 Place, bool On)> closed, List<(Vector2, Vector2)> lines)
    {
        Vector2 pen = closed[0].Place;
        for (int index = 1; index < closed.Count; index++)
        {
            if (closed[index].On)
            {
                lines.Add((pen, closed[index].Place));
                pen = closed[index].Place;
                continue;
            }
            Vector2 start = pen, control = closed[index].Place, end = closed[++index].Place;
            for (int step = 1; step <= LinesPerCurve; step++)
            {
                float t = step / (float)LinesPerCurve;
                Vector2 next = Vector2.Lerp(Vector2.Lerp(start, control, t), Vector2.Lerp(control, end, t), t);
                lines.Add((pen, next));
                pen = next;
            }
        }
        if (pen != closed[0].Place) lines.Add((pen, closed[0].Place));
    }

    float[] Coordinates(byte[] flags, ref int read, int small, int same)
    {
        var result = new float[flags.Length];
        int value = 0;
        for (int index = 0; index < flags.Length; index++)
        {
            if ((flags[index] & small) != 0)
                value += (flags[index] & same) != 0 ? _file[read++] : -_file[read++];
            else if ((flags[index] & same) == 0)
                value += I16((read += 2) - 2);
            result[index] = value;
        }
        return result;
    }

    static void Assume(bool holds)
    {
        if (!holds) throw new NotSupportedException("The shipped font uses a form that this reader does not know.");
    }

    int U16(int at) => BinaryPrimitives.ReadUInt16BigEndian(_file.AsSpan(at));
    int I16(int at) => BinaryPrimitives.ReadInt16BigEndian(_file.AsSpan(at));
    uint U32(int at) => BinaryPrimitives.ReadUInt32BigEndian(_file.AsSpan(at));
}
