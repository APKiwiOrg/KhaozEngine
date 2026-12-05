using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Geometry;
using Xunit;

namespace KhaozEngine.Tests.Locomotion.Contacts;

public class StationaryMeshTraversalTests
{
    [Fact]
    public void ACliffStartEvaluatesOnlyTheTrianglesNearTheCapsule()
    {
        var cliff = SeparatingMeshSweepParityTests.CliffMesh();
        var mesh = new SnapshotMeshShape(cliff.Vertices, cliff.Indices);
        var leaf = Leaf(cliff, mesh, Vector3.Zero);
        var work = new CapsuleSweepWork();
        var scratch = new CapsuleSweepProofScratch();
        var probe = new CapsuleQueryDimensions(0.4f, 0.6f);
        Vector3 centre = new(2.1f, -6.116f, 2.24f);
        var filter = QueryFilter.StaticsOnly;

        var result = CapsuleLeafSweepProof.SweepStationaryMesh(leaf, mesh, probe, centre,
            filter, ref work, scratch, out int evaluated);

        Assert.Equal(CapsuleSweepStatus.Clear, result.Status);
        var candidates = new int[cliff.Indices.Length / 3];
        Assert.True(CapsuleSweepAperture.TryCreate(centre, probe.Radius, probe.Length * 0.5f,
            Vector3.Zero, out var min, out var max));
        PhysicsAabb aperture = new(min, max);
        Assert.True(RepresentedMeshBoundsIndex.For(mesh).TryCollect(aperture, candidates, out int count, out var visited));
        Assert.Equal(SourceOrder(mesh, aperture), candidates[..count]);
        Assert.Equal(count, evaluated);
        Assert.InRange(visited.TriangleBounds, count, cliff.Indices.Length / 3 - 1);
    }

    [Theory]
    [InlineData(true, 2.1f, -6.116f, 2.24f, 4096)]
    [InlineData(true, 2.1f, -6.20f, 2.24f, 4096)]
    [InlineData(true, 2.1f, -6.20f, 2.24f, 32)]
    [InlineData(true, 2.1f, -9.2f, 2.24f, 4096)]
    [InlineData(false, 0.75f, 0.625f, 0.75f, 4096)]
    [InlineData(false, 2f, 0.75f, 1.5f, 4096)]
    [InlineData(false, 8.5f, 1.25f, 9.5f, 4096)]
    public void IndexedStationaryResultsMatchExhaustiveTraversal(bool cliff, float x, float y, float z, int budget)
    {
        TriangleMeshShape source = cliff ? SeparatingMeshSweepParityTests.CliffMesh() : Generated();
        var mesh = new SnapshotMeshShape(source.Vertices, source.Indices);
        Vector3 offset = cliff ? Vector3.Zero : new(128, -64, -32);
        var leaf = Leaf(source, mesh, offset);
        var probe = new CapsuleQueryDimensions(0.4f, 0.6f);
        Vector3 centre = new Vector3(x, y, z) + offset;
        var boundedWork = new CapsuleSweepWork(budget);
        var exhaustiveWork = new CapsuleSweepWork(budget);
        var bounded = CapsuleLeafSweepProof.SweepStationaryMesh(leaf, mesh, probe, centre,
            QueryFilter.StaticsOnly, ref boundedWork, new(), out int boundedEvaluated);
        CapsuleSweepResult exhaustive;
        int exhaustiveEvaluated;
        using (SupportReferenceEvaluation.Begin())
            exhaustive = CapsuleLeafSweepProof.SweepStationaryMesh(leaf, mesh, probe, centre,
                QueryFilter.StaticsOnly, ref exhaustiveWork, new(), out exhaustiveEvaluated);

        Assert.Equal(exhaustive, bounded);
        Assert.Equal(exhaustiveWork.Descendants, boundedWork.Descendants);
        Assert.Equal(exhaustiveWork.Exhausted, boundedWork.Exhausted);
        if (!cliff) Assert.True(boundedEvaluated < exhaustiveEvaluated);
    }

    [Fact]
    public void ClosedBoundsRetainTrianglesThatTouchTheAperture()
    {
        var source = Generated();
        var mesh = new SnapshotMeshShape(source.Vertices, source.Indices);
        var aperture = new PhysicsAabb(new(2, -1, 1.5f), new(2, 1, 1.5f));
        var candidates = new int[mesh.Indices.Length / 3];
        Assert.True(RepresentedMeshBoundsIndex.For(mesh).TryCollect(aperture, candidates, out int count, out _));
        var expected = SourceOrder(mesh, aperture);
        Assert.Equal(new[] { 0, 1, 12, 13 }, expected);
        Assert.Equal(expected, candidates[..count]);
    }

    private static int[] SourceOrder(SnapshotMeshShape mesh, PhysicsAabb aperture)
    {
        var candidates = new List<int>();
        for (int i = 0; i < mesh.Indices.Length; i += 3)
        {
            var a = mesh.Vertices[mesh.Indices[i]];
            var b = mesh.Vertices[mesh.Indices[i + 1]];
            var c = mesh.Vertices[mesh.Indices[i + 2]];
            var lo = Vector3.Min(a, Vector3.Min(b, c));
            var hi = Vector3.Max(a, Vector3.Max(b, c));
            if (lo.X <= aperture.Upper.X && hi.X >= aperture.Lower.X &&
                lo.Y <= aperture.Upper.Y && hi.Y >= aperture.Lower.Y &&
                lo.Z <= aperture.Upper.Z && hi.Z >= aperture.Lower.Z)
                candidates.Add(i / 3);
        }
        return candidates.ToArray();
    }

    private static TriangleMeshShape Generated()
    {
        var points = new List<Vector3>();
        for (int x = 0; x < 6; x++)
            for (int z = 0; z < 6; z++)
                points.AddRange(FootSupportScene.Quad(Point(x, z), Point(x + 1, z), Point(x, z + 1), Point(x + 1, z + 1)));
        return new(points.ToArray(), Enumerable.Range(0, points.Count).ToArray());

        static Vector3 Point(int x, int z) => new(2 * x, (x % 3 - z % 3) * 0.125f, 2 * z);
    }

    private static AdmittedColliderLeaf Leaf(TriangleMeshShape source, SnapshotMeshShape mesh, Vector3 offset) =>
        new(new InstalledColliderLeaf(1, 0, 1, Pose.At(offset), source, ReadOnlyMemory<int>.Empty,
            offset + new Vector3(-64, -256, -64), offset + new Vector3(64, 64, 64), 0, true), mesh);
}
