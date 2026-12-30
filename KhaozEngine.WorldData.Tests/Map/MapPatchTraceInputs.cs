using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace KhaozEngine.Tests.WorldData.MapReading;

internal static class MapPatchTraceInputs
{
    internal static string Valid(int width, int depth, uint seed, string record)
    {
        byte[] heights = new byte[(width + 1) * (depth + 1) * 4];
        byte[] cells = new byte[width * depth * 8];
        byte[] presence = new byte[((width * depth + 63) / 64) * 8];
        BinaryPrimitives.WriteUInt32LittleEndian(heights, seed);
        BinaryPrimitives.WriteUInt32LittleEndian(heights.AsSpan(heights.Length - 4), Dice.Next(seed));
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

    internal const string PrismOverflowCase = "encode-infinity-before-cap";
    internal const string PrismOverflowAtCapacityCase = "encode-infinity-at-cap-in-prism";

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
        string escaped = sample.Replace("ground", "\\u0067round", StringComparison.Ordinal);
        rows.Add(("cut-inside-escape", escaped[..(escaped.IndexOf("\\u0067", StringComparison.Ordinal) + 3)]));
        rows.Add(("cut-before-final-brace", sample[..^1]));
        rows.Add(("at-payload-cap", sample.PadRight(1_048_576)));
        rows.Add(("over-payload-cap", sample.PadRight(1_048_577)));
        rows.Add(("at-depth-cap", new string('[', 16) + "0" + new string(']', 16)));
        rows.Add(("over-depth-cap", new string('[', 17) + "0" + new string(']', 17)));
        rows.Add(("over-record-count", WithArray(sample, "records", 43_691)));
        rows.Add(("over-dependency-count", WithArray(sample, "cornerDependencies", 5)));
        rows.Add(("over-edge-count", WithArray(sample, "edgeSubdivisions", 5)));
        rows.Add(("malformed-records-before-reservation", WithArray(sample, "records", 8192)));
        string packed = Valid(64, 64, 0, "");
        rows.Add(("malformed-patch-lists", WithArray(WithArray(WithArray(packed, "cornerDependencies", 4225),
            "edgeSubdivisions", 16384), "records", 8192)));
        string chain = rows[1].Item2;
        rows.Add(("over-vertex-count", ArrayReplacement(chain, "vertices", 4_098)));
        string opening = rows[4].Item2;
        rows.Add(("over-slot-count", ArrayReplacement(opening, "slotCells", 4_097)));
        void Encoded(string name, string records) => rows.Add((name, Valid(1, 1, 0, records)));
        Encoded("encode-over-cap", PastCapRecord("a"));
        Encoded("encode-cap-before-blank", PastCapRecord("a") + "," + PrismRecord("b", "null", "0"));
        Encoded("encode-cap-before-infinity", PastCapRecord("a") + "," + PrismRecord("b", "\"s\"", "1e39"));
        Encoded(PrismOverflowCase, PrismRecord("a", "\"s\"", "1e39") + "," + PastCapRecord("b"));
        string escapedInstance = '"' + new string('+', 300_000) + '"';
        Encoded("encode-cap-before-blank-in-prism", PrismRecord("a", "null", "0", escapedInstance));
        Encoded("encode-cap-before-infinity-in-prism", PrismRecord("a", "\"s\"", "1e39", escapedInstance));
        string instanceAtCap = '"' + new string('+', 174_654) + "aaa\"";
        Encoded(PrismOverflowAtCapacityCase, PrismRecord("a", "\"s\"", "1e39", instanceAtCap));
        Encoded("encode-infinity-one-over-cap-in-prism", PrismRecord("a", "\"s\"", "1e39",
            instanceAtCap.Insert(instanceAtCap.Length - 1, "a")));
        return rows;
    }

    // An escape makes six canonical bytes of one, so a payload under the cap passes it when it is written.
    private static string PastCapRecord(string id) =>
        "{\"type\":\"space\",\"id\":\"" + id + "\",\"kind\":0,\"parent\":null,\"aliasOf\":null,\"domainTags\":[\""
        + new string('+', 300_000) + "\"],\"walls\":[],\"portals\":[],\"links\":[]}";

    private static string PrismRecord(string id, string storey, string lower, string instance = "null")
    {
        const string owner = """{"id":"r","anchor":{"surfaceId":"g","slotX":"0","slotZ":"0"}}""";
        return "{\"type\":\"prism\",\"id\":\"" + id + "\",\"payloadVersion\":1,\"space\":" + owner + ",\"parent\":" + owner
            + ",\"instanceId\":" + instance + ",\"storeyId\":" + storey
            + ",\"footprint\":{\"frame\":{\"cellUnitMetres\":{\"numerator\":1,\"denominator\":1},"
            + "\"heightUnitMetres\":{\"numerator\":1,\"denominator\":1},\"rowDirection\":\"PositiveZ\",\"datum\":\"WorldY0\"},"
            + "\"rects\":[],\"rings\":[]},\"lowerY\":" + lower + ",\"upperY\":1}";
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
