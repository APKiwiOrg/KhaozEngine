using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace KhaozEngine.Tests.WorldData.MapReading;

internal static class MapPatchTraceInputs
{
    internal static uint Next(uint seed)
    {
        seed ^= seed << 13;
        seed ^= seed >> 17;
        return seed ^ (seed << 5);
    }

    internal static string Valid(int width, int depth, uint seed, string record)
    {
        byte[] heights = new byte[(width + 1) * (depth + 1) * 4];
        byte[] cells = new byte[width * depth * 8];
        byte[] presence = new byte[((width * depth + 63) / 64) * 8];
        BinaryPrimitives.WriteUInt32LittleEndian(heights, seed);
        BinaryPrimitives.WriteUInt32LittleEndian(heights.AsSpan(heights.Length - 4), Next(seed));
        BinaryPrimitives.WriteUInt16LittleEndian(cells, unchecked((ushort)(seed >> 16)));
        cells[4] = (byte)(seed & 3);
        cells[5] = (byte)((seed >> 2) & 3);
        cells[6] = (byte)((seed >> 4) & 31);
        cells[7] = (byte)((seed >> 9) % 3);
        presence[0] = (byte)(seed & 1);
        return """{"key":{"surfaceId":"ground","slotX":"0","slotZ":"0"},"cellMinX":0,"cellMinZ":0,"width":"""
            + width.ToString(CultureInfo.InvariantCulture) + ",\"depth\":" + depth.ToString(CultureInfo.InvariantCulture)
            + ",\"heights\":\"" + Convert.ToBase64String(heights) + "\",\"cells\":\"" + Convert.ToBase64String(cells)
            + "\",\"presence\":\"" + Convert.ToBase64String(presence)
            + "\",\"cornerDependencies\":[],\"edgeSubdivisions\":[],\"records\":[" + record + "]}";
    }

    internal static byte[] Damaged(int rule, uint seed)
    {
        string source = Valid(1, 1, seed, "");
        int at = (int)(Next(seed) % (uint)source.Length);
        if (rule == 0)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(source);
            bytes[at] ^= (byte)(seed % 255 + 1);
            return bytes;
        }

        string[] numbers = ["0", "-1", "65", "2147483648", "1.0", "1e2", "-0"];
        string[] texts = [@"""\u2007""", @"""\uD800""", @"""\u0000""", "\"other\"", "null", "[]"];
        string[] keys = ["Width", "widths", "cellWidth", "w", ""];
        string result = rule switch
        {
            1 => source[..at],
            2 => source.Remove(at, Math.Min((int)(seed % 15 + 1), source.Length - at)),
            3 => source.Insert(1, "\"width\":1,"),
            4 => Move(source, at, (int)(seed % (uint)source.Length)),
            5 => source.Replace("\"width\"", "\"" + keys[(int)(seed % (uint)keys.Length)] + "\"", StringComparison.Ordinal),
            6 => source.Replace("\"width\":1", "\"width\":" + numbers[(int)(seed % (uint)numbers.Length)], StringComparison.Ordinal),
            7 => source.Replace("\"ground\"", texts[(int)(seed % (uint)texts.Length)], StringComparison.Ordinal),
            8 => source + (seed % 2 == 0 ? " []" : "/*x*/"),
            9 => source.Replace("\"heights\":\"", "\"heights\":\"!", StringComparison.Ordinal),
            _ => throw new ArgumentOutOfRangeException(nameof(rule)),
        };
        return Encoding.UTF8.GetBytes(result);
    }

    internal static List<(string Name, string Wire)> Directed(string fixtureFolder)
    {
        string[] inputs = File.ReadAllLines(Path.Combine(fixtureFolder, "patch-inputs.tsv"));
        var rows = new List<(string, string)>(inputs.Length);
        foreach (string line in inputs.AsSpan(1))
        {
            int delimiter = line.IndexOf('\t');
            rows.Add((line[..delimiter], line[(delimiter + 1)..]));
        }
        string sample = Valid(1, 1, 0, "");
        rows.Add(("at-payload-cap", sample.PadRight(1_048_576)));
        rows.Add(("over-payload-cap", sample.PadRight(1_048_577)));
        rows.Add(("at-depth-cap", new string('[', 16) + "0" + new string(']', 16)));
        rows.Add(("over-depth-cap", new string('[', 17) + "0" + new string(']', 17)));
        rows.Add(("over-record-count", WithArray(sample, "records", 43_691)));
        rows.Add(("over-dependency-count", WithArray(sample, "cornerDependencies", 5)));
        rows.Add(("over-edge-count", WithArray(sample, "edgeSubdivisions", 5)));
        string chain = rows[1].Item2;
        rows.Add(("over-vertex-count", ArrayReplacement(chain, "vertices", 4_098)));
        string opening = rows[4].Item2;
        rows.Add(("over-slot-count", ArrayReplacement(opening, "slotCells", 4_097)));
        return rows;
    }

    private static string Move(string source, int from, int to)
    {
        string moved = source.Remove(from, 1).Insert(to, source[from].ToString());
        return moved == source ? " " + moved : moved;
    }

    private static string WithArray(string source, string name, int count) =>
        source.Replace($"\"{name}\":[]", $"\"{name}\":[{Zeros(count)}]", StringComparison.Ordinal);

    private static string ArrayReplacement(string source, string name, int count)
    {
        int start = source.IndexOf($"\"{name}\":[", StringComparison.Ordinal) + name.Length + 4;
        int end = source.LastIndexOf("]}", source.Length - 3, StringComparison.Ordinal);
        return source[..start] + Zeros(count) + source[end..];
    }

    private static string Zeros(int count) => string.Create(count * 2 - 1, 0, static (span, _) =>
    {
        for (int i = 0; i < span.Length; ++i)
            span[i] = (i & 1) == 0 ? '0' : ',';
    });

    internal static byte[] Bytes(string wire) => wire.StartsWith("hex:", StringComparison.Ordinal)
        ? Convert.FromHexString(wire.AsSpan(4))
        : Encoding.UTF8.GetBytes(wire);
}
