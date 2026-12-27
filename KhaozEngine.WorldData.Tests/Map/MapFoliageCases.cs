using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace KhaozEngine.Tests.WorldData.MapReading;

internal sealed class MapFoliageCases
{
    internal sealed record Recipe(string Name, string Form, uint Places, string[] Edits);

    readonly string _layer;
    readonly string _model;
    internal Recipe[] Recipes { get; }

    internal MapFoliageCases(string fixture)
    {
        string[][] rows = File.ReadLines(fixture).Skip(1).Select(line => line.Split('\t')).ToArray();
        _layer = rows.Single(row => row[0] == "layer")[3];
        _model = rows.Single(row => row[0] == "models")[3];
        Recipes = rows.Where(row => row[1] != "template")
            .Select(row => new Recipe(row[0], row[1], uint.Parse(row[2], CultureInfo.InvariantCulture), row[3..])).ToArray();
    }

    static uint Next(ref uint state)
    {
        state ^= state << 13;
        state ^= state >> 17;
        state ^= state << 5;
        return state;
    }

    static string ReplaceOne(string text, string from, string to)
    {
        int index = text.IndexOf(from, StringComparison.Ordinal);
        if (index < 0) throw new InvalidOperationException("Foliage recipe needle not found: " + from);
        return text[..index] + to + text[(index + from.Length)..];
    }

    static string ReplaceList(string text, string name, string list)
    {
        string key = "\"" + name + "\":[";
        int found = text.IndexOf(key, StringComparison.Ordinal);
        if (found < 0) throw new InvalidOperationException("Foliage list not found: " + name);
        int start = found + key.Length - 1;
        int depth = 0;
        for (int end = start; end < text.Length; end++)
        {
            if (text[end] == '[') depth++;
            if (text[end] == ']' && --depth == 0) return text[..start] + list + text[(end + 1)..];
        }
        throw new InvalidOperationException("Foliage recipe has an incomplete list");
    }

    static string Zeros(int count) => "[" + string.Join(",", Enumerable.Repeat("0", count)) + "]";

    static readonly (int X, int Z, int Pack, int Offset)[] Positions =
        [(1, 1, 0, 2180), (0, 0, 0, 52), (2, 2, 1, 52), (0, 1, 0, 1116), (2, 0, 2, 52)];

    static readonly string[] Regions = ["""{"x":0,"z":0}""", """{"x":2,"z":-2}""", """{"x":1,"z":0}"""];

    static string Chunks(string id, uint shift, bool stored)
    {
        string[] rows = new string[Positions.Length];
        for (int index = 0; index < rows.Length; index++)
        {
            int at = (index + (int)shift) % rows.Length;
            (int x, int z, int pack, int offset) = Positions[at];
            string coords = FormattableString.Invariant($"\"x\":{x},\"z\":{z}");
            string region = Regions[pack];
            string regions = pack == 0 ? region + """,{"x":1,"z":0}""" : region;
            rows[index] = stored
                ? FormattableString.Invariant($"{{\"layerId\":\"{id}\",{coords},\"ownerRegion\":{region},\"regions\":[{regions}],\"sha256\":\"@H{at}@\",\"packSha256\":\"@PACK{pack}@\",\"dataOffset\":{offset}}}")
                : FormattableString.Invariant($"{{{coords},\"density\":\"@D{at}@\"}}");
        }
        return "[" + string.Join(",", rows) + "]";
    }

    internal string Make(Recipe row, uint seed, bool stored)
    {
        uint state = seed + 0x1b873593U;
        int randomSeed = unchecked((int)Next(ref state));
        uint weight = Next(ref state) % 31 + 1;
        uint shift = Next(ref state) % (uint)Positions.Length;
        int packShift = (int)(Next(ref state) % 3);
        bool extras = Next(ref state) % 3 != 0 || row.Name == "semantic-layer-duplicate" || row.Name.StartsWith("preflight-", StringComparison.Ordinal);
        string[] encodings = new string[Positions.Length];
        string[] hashes = new string[Positions.Length];
        byte[] density = new byte[1024];
        for (int index = 0; index < encodings.Length; index++)
        {
            for (int sample = 0; sample < density.Length; sample++) density[sample] = (byte)(Next(ref state) & 255);
            encodings[index] = Convert.ToBase64String(density);
            hashes[index] = Convert.ToHexStringLower(SHA256.HashData(density));
        }

        string[] ids = row.Name == "empty-set" ? [] : extras ? ["@L0@", "@L1@", "@L2@"] : ["@L0@"];
        string[] layers = new string[ids.Length];
        string[] packs = new string[ids.Length * 3];
        for (int index = 0; index < ids.Length; index++)
        {
            string id = ids[index];
            string layer = _layer.Replace("@LAYER@", id, StringComparison.Ordinal)
                .Replace("@CHUNKS@", row.Name == "empty-optionals" ? "[]" : Chunks(id, shift, stored), StringComparison.Ordinal);
            if (row.Name == "empty-optionals")
            {
                foreach (string list in new[] { "ownerSupports", "exceptionMasks", "clearanceRules", "compatibilityOrdinals" })
                    layer = ReplaceList(layer, list, "[]");
            }
            if (row.Name is "boundary-models" or "limit-models")
                layer = layer.Replace("""[{"assetId":"model-b","weight":2.5e0},{"assetId":"model-a","weight":@WEIGHT@}]""",
                    "[" + string.Join(",", Enumerable.Repeat(_model, row.Name == "boundary-models" ? 256 : 257)) + "]", StringComparison.Ordinal);
            layers[index] = layer;
            for (int pack = 0; pack < Regions.Length; pack++)
            {
                int count = pack == 0 ? 3 : 1;
                int size = 12 + 1064 * count;
                packs[index * 3 + (pack + 3 - packShift) % 3] = FormattableString.Invariant(
                    $"{{\"layerId\":\"{id}\",\"region\":{Regions[pack]},\"payloadSha256\":\"@PACK{pack}@\",\"chunkCount\":{count},\"byteLength\":{size}}}");
            }
        }

        if (row.Name == "null-section") return "null";
        if (row.Name == "scalar-section") return "0";
        if (row.Name == "wrong-layers")
            return stored ? """{"payloadVersion":1,"layers":{},"packs":[]}""" : """{"payloadVersion":1,"layers":{}}""";
        string text = """{"payloadVersion":1,"layers":[""" + string.Join(",", layers) + "]";
        if (stored) text += ",\"packs\":[" + (row.Name == "empty-optionals" ? "" : string.Join(",", packs)) + "]";
        text += '}';
        switch (row.Name)
        {
            case "capacity-document-chunks":
            case "capacity-document-chunks-exact":
                string heavy = _layer.Replace("@CHUNKS@", Zeros(16_384), StringComparison.Ordinal)
                    .Replace("@LAYER@", "@L0@", StringComparison.Ordinal);
                string layersAtLimit = "[" + string.Join(",", Enumerable.Repeat(heavy, 4));
                if (row.Name == "capacity-document-chunks") layersAtLimit += "," + ReplaceList(heavy, "chunks", "[0]");
                text = ReplaceList(text, "layers", layersAtLimit + "]");
                break;
            case "semantic-layer-duplicate":
                text = text.Replace("@L1@", "@L0@", StringComparison.Ordinal);
                break;
            case "semantic-layer-empty":
                text = text.Replace("@L0@", "", StringComparison.Ordinal);
                break;
            case "stored-missing-packs":
                text = text[..text.LastIndexOf(",\"packs\":", StringComparison.Ordinal)] + "}";
                break;
            case "section-limit":
            case "section-limit-exact":
                return """{ "payloadVersion": /* compact copy omits trivia */ 1, "layers": [] }""";
            default:
                if (row.Edits is ["@COUNT@", string name, string count])
                {
                    text = ReplaceList(text, name, Zeros(int.Parse(count, CultureInfo.InvariantCulture)));
                    if (row.Name == "preflight-count-before-next-layer")
                        text = ReplaceOne(text, "\"id\":\"@L1@\",\"payloadVersion\":1", "\"id\":\"@L1@\",\"payloadVersion\":2");
                }
                else
                    for (int index = 0; index + 1 < row.Edits.Length; index += 2)
                        text = ReplaceOne(text, row.Edits[index], row.Edits[index + 1] == "@DELETE@" ? "" : row.Edits[index + 1]);
                break;
        }

        string support = (seed & 1) == 0
            ? """{"kind":"Surface","surfaceId":"ground"}"""
            : """{"kind":"Space","spaceId":"space","referenceY":-0.0,"searchBelow":2,"searchAbove":3}""";
        text = text.Replace("@SUPPORT@", support, StringComparison.Ordinal)
            .Replace("@SEED@", randomSeed.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("@WEIGHT@", weight.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("@L0@", "layer", StringComparison.Ordinal)
            .Replace("@L1@", "\\uE000", StringComparison.Ordinal)
            .Replace("@L2@", "\\uD800\\uDC00", StringComparison.Ordinal);
        for (int index = 0; index < encodings.Length; index++)
        {
            text = text.Replace(FormattableString.Invariant($"@D{index}@"), encodings[index], StringComparison.Ordinal)
                .Replace(FormattableString.Invariant($"@H{index}@"), hashes[index], StringComparison.Ordinal);
        }
        text = text.Replace("@PACK0@", new string('a', 64), StringComparison.Ordinal)
            .Replace("@PACK1@", new string('b', 64), StringComparison.Ordinal)
            .Replace("@PACK2@", new string('c', 64), StringComparison.Ordinal);
        if (row.Name == "bad-density-canonical")
        {
            const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
            string value = encodings[0];
            value = value[..^3] + alphabet[alphabet.IndexOf(value[^3], StringComparison.Ordinal) + 1] + "==";
            text = text.Replace("@NONCANON@", value, StringComparison.Ordinal);
        }
        if (row.Name == "density-utf16-limit")
            text = text.Replace("@UTF16_LIMIT@", string.Concat(Enumerable.Repeat("\\uD800\\uDC00", 683)) + "AAA", StringComparison.Ordinal);
        if (row.Name == "density-raw-limit")
            text = text.Replace("@RAW_LIMIT@", string.Concat(Enumerable.Repeat("\\u002B", 1369)), StringComparison.Ordinal);
        if (row.Name == "density-token-bytes-exact")
            text = text.Replace("@RAW_EXACT@", string.Concat(Enumerable.Repeat("\\u002B", 1368)), StringComparison.Ordinal);
        if (row.Name == "density-characters-exact")
            text = text.Replace("@CHARS_EXACT@", new string('A', 1368), StringComparison.Ordinal);
        if (row.Name == "density-escaped-ascii-over")
            text = text.Replace("@ESCAPED_ASCII@", string.Concat(Enumerable.Repeat("\\u0041", 1369)), StringComparison.Ordinal);
        if (row.Name == "number-long")
            text = text.Replace("@LONG_EXACT@", "1" + new string('0', 20_000) + "1e-20001", StringComparison.Ordinal);
        if (row.Name == "number-long-overflow")
            text = text.Replace("@LONG_OVERFLOW@", new string('9', 20_000), StringComparison.Ordinal);
        if (row.Name == "cut") return text[..^(1 + (int)seed)];
        return row.Name == "second-value" ? text + " 0" : text;
    }
}
