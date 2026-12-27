using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapPatchTraceTests
{
    private static readonly string FixtureFolder = Path.Combine(AppContext.BaseDirectory, "Fixtures", "map");
    private static readonly uint Seed = 0x352eb791;

    [Fact]
    public void DirectedPatchResultsRetainRefusalIdentifiersAndFindingOrder()
    {
        var rows = new List<string> { "case\tresult" };
        foreach (var (name, wire) in MapPatchTraceInputs.Directed(FixtureFolder))
            rows.Add(name + "\t" + MapPatchTraceRow.Evaluate(MapPatchTraceInputs.Bytes(wire), true,
                expectPrismOverflow: name is MapPatchTraceInputs.PrismOverflowCase or MapPatchTraceInputs.PrismOverflowAtCapacityCase));
        CompareOrUpdate("patch-cases.tsv", rows);
    }

    [Fact]
    public void AnUnmarkedPrismOverflowThrowsInTheTrace()
    {
        var input = MapPatchTraceInputs.Directed(FixtureFolder)
            .Single(row => row.Name == MapPatchTraceInputs.PrismOverflowCase);
        Assert.Throws<ArgumentException>(() => MapPatchTraceRow.Evaluate(MapPatchTraceInputs.Bytes(input.Wire), false));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UnknownBoundarySidePrecedesBlankReference(bool walls)
    {
        const byte invalidSide = 255;
        MapPatchKey anchor = MapPatchTraceRow.Key;
        var boundary = new MapBoundaryRef(new MapRecordRef("", anchor), (MapSide)invalidSide);
        var record = new MapSpaceDoc("room", MapSpaceKind.Cave, null, null, [],
            walls ? [boundary] : [], walls ? [] : [boundary], []);
        var error = Assert.Throws<MapDocumentException>(() => MapSurfaceSemantics.RecordDigest(anchor, record));
        Assert.Equal(MapDocumentRefusal.SchemaEnumUnsupported, error.Reason);
        Assert.Equal("side", error.FieldPath);
        Assert.Equal(typeof(MapSide), error.EnumType);
        Assert.Equal((long)invalidSide, error.ActualInteger);
    }

    [Theory]
    [InlineData(63)]
    [InlineData(64)]
    [InlineData(65)]
    public void OversizedTagListsReportTheBytesAtItem64(int count)
    {
        const int tagSize = 2750;
        const string record = """{"type":"space","id":"room","kind":0,"parent":null,"aliasOf":null,"domainTags":[""";
        string prefix = MapPatchTraceInputs.Valid(1, 1, 0, "")[..^2] + record;
        string tag = '"' + new string('+', tagSize) + '"';
        string bytes = prefix + string.Join(',', Enumerable.Repeat(tag, count))
            + """],"walls":[],"portals":[],"links":[]}]}""";
        var patch = MapSurfacePatchCodec.Decode(Encoding.UTF8.GetBytes(bytes), MapPatchTraceRow.Key);
        if (count == 63)
        {
            Assert.NotEmpty(MapSurfacePatchCodec.Encode(patch));
            return;
        }

        var error = Assert.Throws<MapDocumentException>(() => MapSurfacePatchCodec.Encode(patch));
        Assert.Equal(MapDocumentRefusal.WorkCapacityExceeded, error.Reason);
        Assert.Equal(prefix.Length + 64L * (tagSize * 6 + 3) - 1, error.ActualByteCount);
    }

    [Fact]
    public void SeededPatchGroupsMatchManagedResults()
    {
        var rows = new List<string> { "group\tseed\tcount\tsha256" };
        AddGroup("dimensions", 4096, (i, seed) =>
            Encoding.UTF8.GetBytes(MapPatchTraceInputs.Valid(i % 64 + 1, i / 64 + 1, seed, "")), true);
        AddGroup("rich", 12000, (_, seed) => MapPatchRichInputs.Valid(seed), true);
        AddGroup("members", 25000, (_, seed) => MapPatchRichInputs.DamagedMembers(seed), false);
        string[] kinds = ["flip", "remove", "move", "repeat", "cut"];
        for (int kind = 0; kind < kinds.Length; ++kind)
        {
            int chosen = kind;
            AddGroup("bytes-" + kinds[kind], kinds[kind] == "cut" ? 200 : 10000, (_, seed) => MapPatchRichInputs.DamagedBytes(chosen, seed), false);
        }
        CompareOrUpdate("patch-groups.tsv", rows);

        void AddGroup(string name, int count, Func<int, uint, byte[]> payload, bool valid)
        {
            var output = new StringBuilder();
            uint seed = Seed;
            for (int i = 0; i < count; ++i)
            {
                seed = Dice.Next(seed);
                string row = MapPatchTraceRow.Evaluate(payload(i, seed), valid);
                if (valid && !row.StartsWith("ok|", StringComparison.Ordinal))
                    throw new InvalidOperationException($"{name}/{i} was refused ({row}).");
                output.Append(row).Append('\n');
            }
            string results = output.ToString();
            if (Environment.GetEnvironmentVariable("KE_MAP_PATCH_OUTPUT") is { Length: > 0 } folder)
                File.WriteAllText(Path.Combine(folder, name + ".rows"), results);
            string digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(results)));
            rows.Add(string.Create(CultureInfo.InvariantCulture, $"{name}\t{Seed}\t{count}\t{digest}"));
        }
    }

    private static void CompareOrUpdate(string name, List<string> rows)
    {
        string? update = Environment.GetEnvironmentVariable("KE_MAP_PATCH_UPDATE");
        if (!string.IsNullOrEmpty(update))
        {
            File.WriteAllText(Path.Combine(update, name), string.Join('\n', rows) + "\n");
            return;
        }

        Assert.Equal(File.ReadAllLines(Path.Combine(FixtureFolder, name)), rows);
    }
}
