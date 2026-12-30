using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using KhaozEngine.MapDoc.Editing;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.MapDoc.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Terrain;
using Xunit;

namespace KhaozEngine.Tests.MapDoc;

public sealed partial class NativeMapFoliageTests
{
    const string SummaryTrace = "plant-chunk-summary.tsv";

    /// <summary>Writes what the foliage batch derives from the rows of a chunk, for the native map reader.</summary>
    [Fact]
    public void RowsOfAChunk_GiveTheTracedDigestAnchorAndBounds()
    {
        using var f = new Fixture();
        var trace = new StringBuilder();
        Row(trace, "F", NativeFrameMath.FusedTransforms.ToString(CultureInfo.InvariantCulture));
        var random = new Random(68);
        string[] models = f.Policy.Extents.Keys.Order(StringComparer.Ordinal).ToArray();
        // Range edges at one, two and three ranges, and names that the managed writer escapes.
        (string Layer, int X, int Z, int Rows, float Offset, float Padding)[] chunks =
        [
            ("cover", 0, 0, 0, 0, .35f),
            ("cover", 0, 0, 1, 8, .35f),
            ("b\u00e4nk <&'+\"\\`\u0001 \U0001F33F", -3, 2, 127, -64, 0),
            ("cover", int.MinValue, int.MaxValue, 128, 1_000_000, .125f),
            ("cover", 7, -1, 129, -1_048_576, .35f),
            ("cover", 1, 1, 300, 500, .25f),
        ];
        foreach (var chunk in chunks)
        {
            var extents = models.Select(id => Extent(f.Policy.Extents[id], chunk.Padding, random)).ToArray();
            var samples = Enumerable.Range(0, chunk.Rows).Select(i => Plant(models[random.Next(models.Length)], i,
                chunk.Offset, random)).ToArray();
            var batch = new MapFoliageSampleBatch(chunk.Layer, new(chunk.X, chunk.Z), MapFoliageStatus.Complete,
                "fixed-distribution", samples, new(0, chunk.Rows, 0, 0, 0, 0, 0, 0));
            Input(trace, chunk.Layer, chunk.X, chunk.Z, extents, samples);
            var policy = new NativeFoliagePolicy(f.Policy.Options, extents.ToDictionary(e => e.AssetId, StringComparer.Ordinal));
            using var result = NativeMapFoliage.Assemble(f.Scene, f.Assets, policy, f.Routing, [batch]);
            if (chunk.Rows == 0)
            {
                Assert.Empty(result.GroupsForTests);
                Row(trace, "S", "0", "-");
                continue;
            }
            var group = Assert.Single(result.GroupsForTests);
            Row(trace, "S", "0",
                FormattableString.Invariant($"{group.Anchor.X},{group.Anchor.Y},{group.Anchor.Z}"),
                Bounds(group.Bounds), string.Join(';', Ranges(group.Cover, samples)), group.Digest);
        }
        FarRow(trace, f, models[0]);
        Refusals(trace, models[0], f.Policy.Extents[models[0]]);
        Save(trace);
    }

    // A translation past the integer range has no anchor, and the managed batch throws there.
    static void FarRow(StringBuilder trace, Fixture f, string model)
    {
        var far = Single(model, Matrix4x4.CreateTranslation(1e19f, 0, 0));
        var extents = f.Policy.Extents.Values.OrderBy(e => e.AssetId, StringComparer.Ordinal).ToArray();
        var batch = new MapFoliageSampleBatch("cover", new(0, 0), MapFoliageStatus.Complete, "d", [far],
            new(0, 1, 0, 0, 0, 0, 0, 0));
        Input(trace, "cover", 0, 0, extents, [far]);
        Assert.Throws<OverflowException>(() => NativeMapFoliage.Assemble(f.Scene, f.Assets, f.Policy, f.Routing, [batch]).Dispose());
        Row(trace, "S", "6", "-");
    }

    static MapFoliageSample Single(string model, Matrix4x4 transform) =>
        new(new(new("cover", null, 0, 0), 1, new("legacy-tile", 1, 0)), null, null, model, [], 10,
            transform.Translation, Quaternion.Identity, 1, transform, .5f);

    static MapFoliageModelExtent Extent(MapFoliageModelExtent asset, float padding, Random random)
    {
        var box = asset.BoundsInSourceUnits;
        Vector3 Grow() => new(random.Next(64) / 16f, random.Next(64) / 16f, random.Next(64) / 16f);
        return asset with { BoundsInSourceUnits = new(box.Min - Grow(), box.Max + Grow()), MotionPaddingMetres = padding };
    }

    static MapFoliageSample Plant(string model, int i, float offset, Random random)
    {
        float Next(float scale) => (random.NextSingle() - .5f) * scale;
        // No sine or power: their last bit differs between platforms, and the file is compared as text.
        var transform = new Matrix4x4(Next(4), Next(4), Next(4), 0, Next(4), Next(4), Next(4), 0,
            Next(4), Next(4), Next(4), 0, offset + Next(32), offset * .25f + Next(8), -offset + Next(32), 1);
        // The position is its own column, apart from the translation of the matrix.
        var position = new Vector3(offset + Next(32), Next(8), -offset + Next(32));
        return new(new(new("cover", null, i, 0), 1, new("legacy-tile", 1, 0)), null, null, model, [], 10, position,
            Quaternion.Identity, 1, transform, random.NextSingle());
    }

    /// <summary>The rectangle of each 128 positions, proved against what the cover batch skips at every edge.</summary>
    static IEnumerable<string> Ranges(GroundCoverBatch cover, IReadOnlyList<MapFoliageSample> samples)
    {
        for (int start = 0; start < samples.Count; start += 128)
        {
            var part = samples.Skip(start).Take(128).Select(sample => sample.Position).ToArray();
            float minX = part.Min(p => p.X), minZ = part.Min(p => p.Z), maxX = part.Max(p => p.X), maxZ = part.Max(p => p.Z);
            bool Holds(float x, float z) => cover.SkipOutside(start, new(x, 0, z), 0) == start;
            Assert.True(Holds(minX, minZ) && Holds(maxX, maxZ));
            Assert.False(Holds(MathF.BitDecrement(minX), minZ));
            Assert.False(Holds(minX, MathF.BitDecrement(minZ)));
            Assert.False(Holds(MathF.BitIncrement(maxX), maxZ));
            Assert.False(Holds(maxX, MathF.BitIncrement(maxZ)));
            yield return string.Join(',', Word(minX), Word(minZ), Word(maxX), Word(maxZ));
        }
    }

    static void Refusals(StringBuilder trace, string model, MapFoliageModelExtent asset)
    {
        var good = asset with { MotionPaddingMetres = 0 };
        var box = good.BoundsInSourceUnits;
        var plain = Matrix4x4.CreateTranslation(1, 2, 3);
        Matrix4x4 With(Func<Matrix4x4, Matrix4x4> change) => change(plain);
        var matrices = new[]
        {
            With(m => { m.M11 = float.PositiveInfinity; return m; }), With(m => { m.M42 = float.NaN; return m; }),
            With(m => { m.M14 = 1; return m; }), With(m => { m.M24 = 1; return m; }),
            With(m => { m.M34 = 1; return m; }), With(m => { m.M44 = 2; return m; }),
            With(m => { m.M11 = float.MaxValue; m.M21 = float.MaxValue; m.M31 = float.MaxValue; return m; }),
        };
        var lists = new List<(MapFoliageModelExtent[] Extents, Matrix4x4 Transform)>
        {
            ([], plain), ([good with { AssetId = "another" }], plain), ([good, good], plain),
            ([good, good with { AssetId = " \u00a0" }], plain), ([good with { SourceUnitsToMetres = 0 }], plain),
            ([good with { SourceUnitsToMetres = -1 }], plain), ([good with { SourceUnitsToMetres = float.NaN }], plain),
            ([good with { MotionPaddingMetres = -1 }], plain),
            ([good with { MotionPaddingMetres = float.PositiveInfinity }], plain),
            ([good with { BoundsInSourceUnits = new(box.Min with { X = float.NaN }, box.Max) }], plain),
            ([good with { BoundsInSourceUnits = new(box.Min, box.Max with { Y = float.PositiveInfinity }) }], plain),
            ([good with { BoundsInSourceUnits = new(box.Min with { X = box.Max.X + 1 }, box.Max) }], plain),
            ([good with { BoundsInSourceUnits = new(box.Min with { Y = box.Max.Y + 1 }, box.Max) }], plain),
            ([good with { BoundsInSourceUnits = new(box.Min with { Z = box.Max.Z + 1 }, box.Max) }], plain),
            // Accepted: an unused extent that is valid changes nothing.
            ([good, good with { AssetId = "another" }], plain),
        };
        lists.AddRange(matrices.Select(matrix => (new[] { good }, matrix)));
        // Corners that are both zeros on x: the bounds take the lower and the upper one as Math.Min and Math.Max do.
        var zeros = new Matrix4x4(1, 0, 0, 0, -0f, 1, 0, 0, -0f, 0, 1, 0, -0f, 0, 0, 1);
        foreach (var (low, high) in new[] { (0f, -0f), (-0f, 0f) })
            lists.Add(([good with { BoundsInSourceUnits = new(new(low, 1, 1), new(high, 2, 2)) }], zeros));
        foreach (var (extents, transform) in lists)
        {
            MapFoliageSample[] samples = [Single(model, transform)];
            var batch = new MapFoliageSampleBatch("cover", new(0, 0), MapFoliageStatus.Complete, "d", samples,
                new(0, 1, 0, 0, 0, 0, 0, 0));
            var handoff = MapFoliageRenderHandoff.Create(batch, extents);
            Input(trace, "cover", 0, 0, extents, samples);
            Row(trace, "H", ((int)handoff.Status).ToString(CultureInfo.InvariantCulture),
                handoff.Bounds is { } bounds ? Bounds(bounds) : "-");
        }
        // The extents are checked before the rows, so a chunk without plants refuses them too.
        var empty = new MapFoliageSampleBatch("cover", new(0, 0), MapFoliageStatus.Complete, "d", [],
            new(0, 0, 0, 0, 0, 0, 0, 0));
        Input(trace, "cover", 0, 0, [good, good], []);
        Row(trace, "H", ((int)MapFoliageRenderHandoff.Create(empty, [good, good]).Status).ToString(CultureInfo.InvariantCulture), "-");
    }

    static void Input(StringBuilder trace, string layer, int x, int z, IReadOnlyList<MapFoliageModelExtent> extents,
        IReadOnlyList<MapFoliageSample> samples)
    {
        Row(trace, "K", Convert.ToHexStringLower(Encoding.UTF8.GetBytes(layer)), x.ToString(CultureInfo.InvariantCulture),
            z.ToString(CultureInfo.InvariantCulture));
        foreach (var e in extents)
        {
            var box = e.BoundsInSourceUnits;
            Row(trace, "E", Convert.ToHexStringLower(Encoding.UTF8.GetBytes(e.AssetId)), string.Join(',',
                new[] { box.Min.X, box.Min.Y, box.Min.Z, box.Max.X, box.Max.Y, box.Max.Z, e.SourceUnitsToMetres,
                    e.MotionPaddingMetres }.Select(Word)));
        }
        foreach (var sample in samples)
        {
            var m = sample.Transform;
            var p = sample.Position;
            Row(trace, "R", Convert.ToHexStringLower(Encoding.UTF8.GetBytes(sample.AssetId)), string.Join(',',
                new[] { sample.ThinningRank, p.X, p.Y, p.Z, m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24,
                    m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44 }.Select(Word)));
        }
    }

    static string Bounds(MapBox3 box) =>
        string.Join(',', new[] { box.MinX, box.MinY, box.MinZ, box.MaxX, box.MaxY, box.MaxZ }
            .Select(value => BitConverter.DoubleToInt64Bits(value).ToString(CultureInfo.InvariantCulture)));

    static string Word(float value) => BitConverter.SingleToInt32Bits(value).ToString(CultureInfo.InvariantCulture);
    static void Row(StringBuilder trace, params string[] cells) => trace.AppendJoin('\t', cells).Append('\n');

    static void Save(StringBuilder trace)
    {
        if (Environment.GetEnvironmentVariable("KE_MAP_FOLIAGE_WINDOW_UPDATE") is { } directory)
            File.WriteAllText(Path.Combine(directory, SummaryTrace), trace.ToString());
        else
            Assert.Equal(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", SummaryTrace))
                .ReplaceLineEndings("\n"), trace.ToString());
    }
}
