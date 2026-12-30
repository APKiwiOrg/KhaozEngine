using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.MapDoc.Render3D;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Water;
using Xunit;

namespace KhaozEngine.Tests.MapDoc;

[Trait("Issue", "2318")]
public sealed class NativeMapTerrainFeatherIndexTests
{
    [Theory]
    [InlineData(0L)]
    [InlineData(1L << 39)]
    [InlineData(-(1L << 39))]
    public void CellBorderAndScaledDiagonal_KeepEveryMeshBit(long origin)
    {
        var outline = new[]
        {
            Edge(origin, -3, 0, -3, 16),
            Edge(origin, 16, 0, 8, 8),
            Edge(origin, 8, 8, 0, 16),
            Edge(origin, 16, 0, 16, -16),
            Edge(origin, -3, 16, -6, 16),
            Edge(origin, -6, 16, -6, -16),
        };
        var (actual, work) = Build(origin, outline);
        var (expected, full) = Build(origin, outline, fullOutline: true);
        Assert.Equal(full.Samples, work.Samples);
        Assert.True(work.Distances < full.Distances);
        AssertMeshBits(expected, actual);
    }

    [Theory]
    [InlineData(0L, 0, false)]
    [InlineData(0L, 4, false)]
    [InlineData(1L << 42, 8, false)]
    [InlineData(0L, 8, true)]
    public void EmptySmallDistantAndOversizedOutlines_KeepFullWalkAnswers(long origin, int length, bool oversized)
    {
        var outline = OutlinePath(origin, length);
        if (oversized) outline[0] = Edge(origin, 0, 0, 1 << 27, 1 << 27);
        var (actual, work) = Build(origin, outline);
        var (expected, full) = Build(origin, outline, fullOutline: true);
        Assert.Equal(full.Distances, work.Distances);
        AssertMeshBits(expected, actual);
    }

    [Theory]
    [InlineData(16)]
    [InlineData(32)]
    public void CrowdedShortEdgesKeepMeshBitsWithFewerDistanceChecks(int side)
    {
        var outline = new MapTerrainPaint.Edge[side * side];
        for (int z = 0; z < side; z++)
            for (int x = 0; x < side; x++)
            {
                var a = new MapWideXz(MapWideRational.From(new MapExactValue(x + 3, 256)),
                    MapWideRational.From(new MapExactValue(z + 3, 256)));
                outline[z * side + x] = new(a, a with { X = a.X.Add(MapWideRational.From(new MapExactValue(1, 512))) });
            }

        var (actual, work) = Build(0, outline);
        var (expected, full) = Build(0, outline, fullOutline: true);
        Assert.Equal(full.Samples, work.Samples);
        Assert.InRange(work.Distances, 1, full.Distances * 3 / 4);
        AssertMeshBits(expected, actual);
    }

    [Fact]
    public void LongDiagonalOutlineLeavesRoomForTheNextCrowdedIndex()
    {
        var longEdges = new MapTerrainFeatherIndex.Outline();
        var crowded = new MapTerrainFeatherIndex.Outline();
        for (int i = 0; i < 128; i++)
        {
            var a = SmallPoint(i % 8, i / 8);
            var b = SmallPoint(i % 8 + 384, i / 8 + 384);
            longEdges.Add(new(a, b));
        }
        for (int i = 0; i < 512; i++)
            crowded.Add(new(SmallPoint(i % 16, i / 16), SmallPoint(i % 16 + 1, i / 16)));

        var roomy = Count(900_000);
        Assert.InRange(roomy.First, longEdges.Count, 32 * longEdges.Count);
        Assert.InRange(roomy.Second, crowded.Count, 32 * crowded.Count);
        long tightLimit = 2 * 128 + 24L * (roomy.First + roomy.Second) - 1;
        var tight = Count(tightLimit);
        Assert.Equal(roomy.First, tight.First);
        Assert.True(tight.Second < roomy.Second);
        var work = new MapTerrainFeatherWork();
        work.Charge((int)MapTerrainFeatherWork.Limit);
        var over = Assert.Throws<MapSceneCapacityException>(() => work.Charge(1));
        string[] rows =
        [
            FormattableString.Invariant($"index\t900000\t{roomy.First}\t{roomy.Second}"),
            FormattableString.Invariant($"index\t{tightLimit}\t{tight.First}\t{tight.Second}"),
            FormattableString.Invariant($"work\t{(int)over.Capacity.Finding.Reason}\t{over.LimitName}\t{over.Requested}\t{over.Allowance}")
        ];
        const string name = "terrain-feather-work.tsv";
        if (Environment.GetEnvironmentVariable("KE_MAP_TERRAIN_UPDATE") is { } output)
            File.WriteAllText(Path.Combine(output, name), string.Join('\n', rows) + "\n");
        else
            Assert.Equal(File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", name)), rows);

        (int First, int Second) Count(long bytes)
        {
            var longOutline = new MapTerrainFeatherIndex.Outline();
            var denseOutline = new MapTerrainFeatherIndex.Outline();
            longOutline.AddRange(longEdges);
            denseOutline.AddRange(crowded);
            var boundaries = new Dictionary<MapTerrainPaint.FeatherKey, IReadOnlyList<MapTerrainPaint.Edge>>
            {
                [new(new("floor", null), 11)] = longOutline,
                [new(new("other", null), 11)] = denseOutline,
            };
            var admission = new MapSceneAdmission(new(MaxPreparedBytes: bytes));
            using var outlines = new MapTerrainFeatherIndex.Cache(admission, boundaries);
            return (Assert.IsType<MapTerrainFeatherIndex>(outlines.For(longOutline)).EntryCount,
                Assert.IsType<MapTerrainFeatherIndex>(outlines.For(denseOutline)).EntryCount);
        }
    }

    static MapWideXz SmallPoint(long x, long z) =>
        new(MapWideRational.From(new MapExactValue(x, 256)), MapWideRational.From(new MapExactValue(z, 256)));

    [Fact]
    public void EdgeWorkRefusesBeforeTheFirstSampleThatDoesNotFit()
    {
        var outline = OutlinePath(0, 8);
        var refusal = Assert.Throws<MapSceneCapacityException>(() => Build(0, outline, fullOutline: true, maxEdgeChecks: 15));
        Assert.Equal(new MapSceneCapacity("MaxTerrainFeatherEdgeChecks", 16, 15), refusal.Capacity);
        Assert.Equal(KhaozEngine.MapDoc.MapDocumentRefusal.WorkCapacityExceeded, refusal.Capacity.Finding.Reason);
    }

    internal static void AssertMeshBits(MapTerrainResource expected, MapTerrainResource actual)
    {
        Assert.Equal(expected.FaceKeys, actual.FaceKeys);
        Assert.Equal(expected.BorrowMesh.Indices32, actual.BorrowMesh.Indices32);
        Assert.True(MemoryMarshal.AsBytes(expected.BorrowMesh.Vertices.AsSpan())
            .SequenceEqual(MemoryMarshal.AsBytes(actual.BorrowMesh.Vertices.AsSpan())));
    }

    static MapTerrainPaint.Edge[] OutlinePath(long origin, int length) => Enumerable.Range(0, length)
        .Select(i => Edge(origin, i * 16 - 16, 0, i * 16, 0)).ToArray();

    static MapTerrainPaint.Edge Edge(long origin, int ax, int az, int bx, int bz) =>
        new(MapWidePoint.From(Point(origin, ax, az)).Xz, MapWidePoint.From(Point(origin, bx, bz)).Xz);

    static MapExactPoint Point(long origin, int x, int z) =>
        new(new(checked(origin * 16 + x), 16), new(x + z, 32), new(checked(origin * 16 + z), 16));

    static (MapTerrainResource Mesh, MapTerrainFeatherIndex.Work Work) Build(long origin,
        IReadOnlyList<MapTerrainPaint.Edge> outline, bool fullOutline = false, long maxEdgeChecks = MapTerrainFeatherWork.Limit)
    {
        var anchor = new MapSubmissionAnchor(origin, 0, origin);
        var edges = new MapTerrainFeatherIndex.Outline();
        edges.AddRange(outline);
        var canonical = new Dictionary<MapFaceKey, MapTerrainCanonicalFace>();
        var boundaries = new Dictionary<MapTerrainPaint.FeatherKey, IReadOnlyList<MapTerrainPaint.Edge>>();
        var partitions = new List<MapTerrainPartition>();
        for (int i = -1; i <= 0; i++)
        {
            var key = new MapFaceKey("floor", new("floor", i, 0), 0, 0, 0, MapSide.Front);
            var paint = new MapPaintCoverage(key, 10, 11, true, true);
            var triangle = new MapExactTriangle(Point(origin, i * 16, 0), Point(origin, i * 16 + 16, 0),
                Point(origin, i * 16, 16));
            canonical.Add(key, new(new(key, MapFaceRole.SupportFloor, 0, 1, 2, Vector3.UnitY), triangle, paint, anchor));
            var partition = new MapTerrainPartition(key, null, paint, [triangle.A, triangle.B, triangle.C]);
            partitions.Add(partition);
            boundaries.Add(MapTerrainPaint.Key(partition), edges);
        }
        var (closure, ids) = NativeRenderAssetFixtures.TexturelessMaterials(2);
        var proofs = MapRenderExtentValidator.Validate(closure, [], new(new())).Proofs!;
        using var input = MapPreparedInputLease.LoadSelected(closure, [], ids, proofs, new(new())).Input!;
        var materials = new MapTerrainMaterialSet([new(10, input.Materials[ids[0]]), new(11, input.Materials[ids[1]])]);
        var work = new MapTerrainFeatherIndex.Work { FullOutlineForTests = fullOutline };
        using var observed = work.ObserveForTests();
        var admission = new MapSceneAdmission(new(MaxPreparedBytes: 1_000_000));
        using var scratch = admission.Workspace();
        scratch.Reserve(MapTerrainMesh.WorkspaceBytes(partitions, canonical));
        using var outlines = new MapTerrainFeatherIndex.Cache(admission, boundaries, maxEdgeChecks);
        return (MapTerrainMesh.Build(partitions, canonical, anchor, materials, boundaries, outlines), work);
    }
}
