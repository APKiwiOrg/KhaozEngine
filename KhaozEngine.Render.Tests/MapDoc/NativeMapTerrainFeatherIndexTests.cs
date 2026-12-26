using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.MapDoc.Render3D;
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
        var outline = Path(origin, length);
        if (oversized) outline[0] = Edge(origin, 0, 0, 1 << 27, 1 << 27);
        var (actual, work) = Build(origin, outline);
        var (expected, full) = Build(origin, outline, fullOutline: true);
        Assert.Equal(full.Distances, work.Distances);
        AssertMeshBits(expected, actual);
    }

    [Fact]
    public void DoublingThePathAcrossPatches_KeepsDistanceWorkPerSample()
    {
        var shortPath = Path(0, 8);
        var longPath = Path(0, 16);
        var (_, shortWork) = Build(0, shortPath);
        var (_, longWork) = Build(0, longPath);
        Assert.True(shortWork.Samples > 0);
        Assert.Equal(shortWork.Samples, longWork.Samples);
        Assert.True(shortWork.Distances > 0);
        Assert.Equal(shortWork.Distances, longWork.Distances);
        Assert.True(longWork.Distances < longWork.Samples * shortPath.Length);
    }

    internal static void AssertMeshBits(MapTerrainResource expected, MapTerrainResource actual)
    {
        Assert.Equal(expected.FaceKeys, actual.FaceKeys);
        Assert.Equal(expected.BorrowMesh.Indices32, actual.BorrowMesh.Indices32);
        Assert.True(MemoryMarshal.AsBytes(expected.BorrowMesh.Vertices.AsSpan())
            .SequenceEqual(MemoryMarshal.AsBytes(actual.BorrowMesh.Vertices.AsSpan())));
    }

    static MapTerrainPaint.Edge[] Path(long origin, int length) => Enumerable.Range(0, length)
        .Select(i => Edge(origin, i * 16 - 16, 0, i * 16, 0)).ToArray();

    static MapTerrainPaint.Edge Edge(long origin, int ax, int az, int bx, int bz) =>
        new(MapWidePoint.From(Point(origin, ax, az)).Xz, MapWidePoint.From(Point(origin, bx, bz)).Xz);

    static MapExactPoint Point(long origin, int x, int z) =>
        new(new(checked(origin * 16 + x), 16), new(x + z, 32), new(checked(origin * 16 + z), 16));

    static (MapTerrainResource Mesh, MapTerrainFeatherIndex.Work Work) Build(long origin,
        IReadOnlyList<MapTerrainPaint.Edge> outline, bool fullOutline = false)
    {
        var anchor = new MapSubmissionAnchor(origin, 0, origin);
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
            boundaries.Add(MapTerrainPaint.Key(partition), outline);
        }
        var (closure, ids) = NativeRenderAssetFixtures.TexturelessMaterials(2);
        var proofs = MapRenderExtentValidator.Validate(closure, [], new(new())).Proofs!;
        using var input = MapPreparedInputLease.LoadSelected(closure, [], ids, proofs, new(new())).Input!;
        var materials = new MapTerrainMaterialSet([new(10, input.Materials[ids[0]]), new(11, input.Materials[ids[1]])]);
        var work = new MapTerrainFeatherIndex.Work { FullOutlineForTests = fullOutline };
        using var observed = work.ObserveForTests();
        return (MapTerrainMesh.Build(partitions, canonical, anchor, materials, boundaries,
            MapTerrainMesh.WorkspaceBytes(partitions, canonical)), work);
    }
}
