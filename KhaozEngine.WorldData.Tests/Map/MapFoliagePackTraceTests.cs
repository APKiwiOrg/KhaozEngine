using System;
using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Foliage;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapFoliagePackTraceTests
{
    static readonly string Fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "map");

    [Fact]
    public void Density_pack_records_and_refusals_match_in_read_order()
    {
        var output = new StringBuilder();
        foreach (string path in Directory.GetFiles(Path.Combine(Fixture, "maps"), "*.pack", SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal))
        {
            string key = Path.GetRelativePath(Fixture, path).Replace(Path.DirectorySeparatorChar, '/');
            Row(output, "file", key, "clean", File.ReadAllBytes(path));
        }
        foreach (string damage in new[] { "short", "large", "magic", "zero", "negative", "count", "length",
            "key-x", "key-z", "duplicate", "order", "raw-hash", "early-key", "early-hash" })
            Row(output, "directed", "7", damage, Damage(Generated(7), damage));
        string[] faults = ["key-x", "key-z", "duplicate", "order", "raw-hash", "early-key", "early-hash", "length"];
        for (int seed = 0; seed < 24; seed++)
        {
            string tag = Number(seed);
            Row(output, "seed", tag, "clean", Generated(seed));
            string damage = faults[seed % faults.Length];
            Row(output, "seed", tag, damage, Damage(Generated(seed), damage));
        }
        if (Environment.GetEnvironmentVariable("KE_MAP_FOLIAGE_PACK_UPDATE") is { } directory)
            File.WriteAllText(Path.Combine(directory, "foliage-packs.tsv"), output.ToString());
        else
            Assert.Equal(File.ReadAllText(Path.Combine(Fixture, "foliage-packs.tsv")).ReplaceLineEndings("\n"), output.ToString());
    }

    static byte[] Generated(int seed)
    {
        var rows = Enumerable.Range(0, 2 + seed % 5).Select(row =>
        {
            int x = (seed % 2 == 0 ? 32760 : seed % 11) + row % 3;
            int z = (seed % 3 == 0 ? 32760 : seed % 17) + row / 3;
            byte[] values = Enumerable.Range(0, MapFoliageChunk.ByteLength)
                .Select(index => (byte)((seed * 37 + row * 19 + index * 3) ^ (index >> 3))).ToArray();
            return new MapFoliageChunk(new(x, z), values);
        }).ToArray();
        return MapFoliageRegionPack.Encode(rows);
    }

    static byte[] Damage(byte[] bytes, string damage)
    {
        const int first = MapFoliageRegionPack.HeaderLength;
        const int second = first + MapFoliageRegionPack.RecordLength;
        switch (damage)
        {
            case "short": return bytes[..(first - 1)];
            case "large": return new byte[MapFoliageRegionPack.MaxByteLength + 1];
            case "magic": bytes[0] ^= 1; break;
            case "zero": BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8), 0); break;
            case "negative": BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8), -1); break;
            case "count": BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8), 16385); break;
            case "length": return bytes[..^1];
            case "key-x": BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(first), -1); break;
            case "key-z": BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(first + 4), 32768); break;
            case "duplicate": bytes.AsSpan(first, 8).CopyTo(bytes.AsSpan(second, 8)); break;
            case "order": BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(second), 0);
                BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(second + 4), 0); break;
            case "raw-hash": bytes[MapFoliageRegionPack.DataOffset(0)] ^= 1; break;
            case "early-key":
                BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(first), -1);
                bytes[MapFoliageRegionPack.DataOffset(0)] ^= 1;
                break;
            case "early-hash":
                bytes[MapFoliageRegionPack.DataOffset(0)] ^= 1;
                BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(second), -1);
                break;
        }
        return bytes;
    }

    static void Row(StringBuilder output, string kind, string name, string damage, byte[] bytes)
    {
        string answer;
        try
        {
            answer = string.Join(';', MapFoliageRegionPack.Decode(bytes).Select(row =>
                FormattableString.Invariant($"{row.Key.X}/{row.Key.Z}/{row.Sha256}")));
        }
        catch (MapDocumentException error)
        {
            answer = MapPrefabDocumentTraceTests.Fields(MapDocumentFinding.FromException(error)!);
        }
        output.AppendJoin('\t', kind, name, damage, answer).Append('\n');
    }

    static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);
}
