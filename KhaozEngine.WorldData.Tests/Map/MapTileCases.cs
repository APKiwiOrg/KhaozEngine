using System;
using System.Globalization;
using System.Text;

namespace KhaozEngine.Tests.WorldData.MapReading;

internal static class MapTileCases
{
    static readonly string[] Numbers = ["-0", "1e-45", "16.999998", "8.75e-1", "3"];
    static readonly string[] Identities = ["z", "a", """\uE000""", """\uD800\uDC00""", "b"];
    static readonly string[] Names = ["placements", "spawns", "playerSpawns"];
    static readonly (string From, string To)[] Changes =
    [
        ("\"kind\":\"kit\"", "\"kind\":\"kit\",\"KiNd\":\"kit\""),
        ("\"archetypeId\":\"npc\"", "\"archetypeId\":false"),
        ("\"tags\":[", "\"extraTags\":["),
        ("\"kind\":\"kit\"", "\"numericId\":false,\"kind\":\"kit\""),
        ("\"tileX\":0", "\"tileX\":\"0\""),
        ("\"yaw\":", "\"badYaw\":"),
        ("\"enabled\":true", "\"enabled\":\"true\""),
    ];

    internal static byte[] Input(bool document, string group, uint index)
    {
        uint seed = unchecked((index + 1u) * 0x9e3779b9u);
        bool damage = group != "valid";
        var text = new StringBuilder(document
            ? """
              {"formatVersion":9,"id":"trace","tileSize":17,"bounds":{"minX":-100,"minZ":-100,"maxX":100,"maxZ":100},"playableBounds":{"minX":-100,"minZ":-100,"maxX":100,"maxZ":100},"resolverIdentity":{"payloadVersion":1,"resolverVersion":2},"supportRecipe":"AuthoredBindingsV2","numericIdHighWaterMark":"9223372036854775807"
              """
            : "{\"$schema\":\"annotation\"}");
        if (!document) text.Length--;
        for (int list = 0; list < Names.Length; list++)
        {
            text.Append(",\"").Append(Names[list]).Append("\":[");
            uint count = Next(ref seed) % 5 + (damage ? 1u : 0u);
            uint first = Next(ref seed) % (uint)Identities.Length;
            for (uint row = 0; row < count; row++)
            {
                if (row != 0) text.Append(',');
                text.Append("{\"id\":\"").Append(Identities[(row + first) % Identities.Length]).Append("\",\"x\":")
                    .Append(Numbers[Next(ref seed) % Numbers.Length]).Append(",\"z\":").Append(Numbers[Next(ref seed) % Numbers.Length]);
                if (list == 0)
                {
                    text.Append(",\"kind\":\"kit\",\"scale\":").Append(Numbers[2 + Next(ref seed) % 3]);
                    if (Next(ref seed) % 2 == 0)
                        text.Append(",\"y\":null,\"displayName\":\"display\",\"numericId\":\"")
                            .Append(row == 0 ? "9223372036854775807" : row.ToString(CultureInfo.InvariantCulture)).Append('"');
                    if (!document && Next(ref seed) % 2 == 0)
                        text.Append(""","supportBinding":{"kind":"Space","spaceId":"hall","referenceY":2,"searchAbove":0.5}""");
                }
                else
                {
                    text.Append(",\"enabled\":").Append(Next(ref seed) % 2 == 0 ? "false" : "true");
                    if (list == 1) text.Append(",\"archetypeId\":\"npc\"");
                    else text.Append(",\"yaw\":").Append(Numbers[Next(ref seed) % Numbers.Length]);
                }
                text.Append(Next(ref seed) % 2 == 0 ? ""","tags":["tagAlpha","b","\u00e9"]}""" : ""","tags":["tagAlpha"]}""");
            }
            text.Append(']');
        }

        text.Append(document ? ""","terrainOverrides":{"cellSize":0.5,"tiles":[""" : ""","sculpt":[""");
        if (Next(ref seed) % 8 == 0 || (group == "member" && index % 17 == 0))
        {
            text.Append("""{"tileX":0,"tileZ":0,"deltas":[""").Append(Numbers[Next(ref seed) % Numbers.Length]);
            for (uint i = 1; i < 1024; i++) text.Append(i == index % 31 ? ",1e-45" : ",0");
            text.Append("]}");
        }
        text.Append(document ? "]}}" : "]}");

        string rendered = text.ToString();
        if (group == "member")
        {
            uint start = Next(ref seed) % (uint)Changes.Length;
            uint count = 1 + Next(ref seed) % 3;
            uint applied = 0;
            for (uint i = 0; i < Changes.Length && applied < count; i++)
            {
                var (from, to) = Changes[(start + i) % Changes.Length];
                int at = rendered.IndexOf(from, StringComparison.Ordinal);
                if (at < 0) continue;
                rendered = string.Concat(rendered.AsSpan(0, at), to, rendered.AsSpan(at + from.Length));
                applied++;
            }
        }
        byte[] bytes = Encoding.UTF8.GetBytes(rendered);
        if (group == "byte")
        {
            ReadOnlySpan<byte> tag = "tagAlpha"u8;
            var remaining = bytes.AsSpan();
            uint count = 1 + Next(ref seed) % 3;
            for (uint i = 0; i < count; i++)
            {
                int at = remaining.IndexOf(tag);
                if (at < 0) break;
                int offset = (int)(Next(ref seed) % tag.Length);
                remaining[at + offset] = index % 2 == 0 ? (byte)0xff : (byte)'\t';
                remaining = remaining[(at + tag.Length)..];
            }
        }
        return bytes;
    }

    static uint Next(ref uint state)
    {
        state ^= state << 13;
        state ^= state >> 17;
        state ^= state << 5;
        return state;
    }
}
