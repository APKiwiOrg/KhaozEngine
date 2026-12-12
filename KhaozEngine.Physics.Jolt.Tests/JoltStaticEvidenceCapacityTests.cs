using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Native.Interop;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Geometry;
using KhaozEngine.Physics.Jolt;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Physics.Jolt;

public sealed class JoltStaticEvidenceCapacityTests
{
    [Fact, Trait("Category", "Native")]
    public void AuthoredBoundsWidenOnlyTheLeafThatCanTouchTheAperture()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        var snapshot = PhysicsEvidenceSnapshot.CreateStaging(world);
        var leaves = snapshot.Stage(1, 2);
        leaves[0] = Leaf(0, -4, 0);
        leaves[1] = Leaf(1, 4, 1);
        snapshot.Index.Prepare();
        var input = new PhysicsProofInput(snapshot, new(1, QueryFilter.StaticsOnly, SourceWorld: world));
        var bounds = new PhysicsAabb(new(-2), new(2));
        int[] candidates = new int[2];
        int work = 16;

        Assert.Equal(PhysicsEvidenceStatus.Complete, input.CollectStaticEvidence(bounds, candidates, ref work, out int count));
        Assert.Equal(1, Assert.Single(candidates[..count]));
        Assert.Equal(PhysicsEvidenceStatus.Complete, input.Collect(bounds, candidates, out count));
        Assert.Equal(0, count);
    }

    [Fact, Trait("Category", "Native")]
    public void ExcludingARemoteUnboundedLeafPreservesBranchPruning() => CheckPruning(0, true);

    [Theory, Trait("Category", "Native")]
    [InlineData(false)]
    [InlineData(true)]
    public void ExcludedLeafPreservesFiveVisitsAroundTheThirdLeaf(bool unbounded) => CheckPruning(2, unbounded);

    private static void CheckPruning(int local, bool unbounded)
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        var snapshot = PhysicsEvidenceSnapshot.CreateStaging(world);
        var leaves = snapshot.Stage(1, 4);
        for (int i = 0; i < leaves.Length; i++)
            leaves[i] = Leaf(i, 16 * (i - local), i == 3 && unbounded ? float.PositiveInfinity : 0);
        snapshot.Index.Prepare();
        var input = new PhysicsProofInput(snapshot, new(1, QueryFilter.StaticsOnly, new[] { 3 }, SourceWorld: world));
        Span<int> selected = stackalloc int[1];
        int work = 5;
        Assert.Equal(PhysicsEvidenceStatus.Complete, input.CollectStaticEvidence(new(new(-2), new(2)), selected, ref work, out int count));
        Assert.Equal(1, count);
        Assert.Equal(local, selected[0]);
    }

    private static AdmittedColliderLeaf Leaf(int id, float x, float drift)
    {
        var center = new Vector3(x, 0, 0);
        var box = new BoxShape(Vector3.One);
        return new(new(id, 0, 1, Pose.At(center), box, default, center - Vector3.One, center + Vector3.One, 0, true)
            { AuthoredDriftMetres = drift }, box);
    }

    [Fact, Trait("Category", "Native")]
    public unsafe void AnExcludedUnboundedDriftLeafDoesNotRefuseTheView()
    {
        StaticHandle remote = default;
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default,
            (bool shape, uint kind, void* payload, int status, ref khaoz_counts counts) =>
            {
                if (shape || payload is null || status != 0 ||
                    kind != (uint)khaoz_leaf_record_kind.KHAOZ_RECORD_LIVE_LEAF_EVIDENCE) return status;
                foreach (ref var row in new Span<khaoz_leaf_evidence>(payload, checked((int)counts.written)))
                    if (row.bounds.logical_id == (ulong)remote.Value) row.authored_drift = float.PositiveInfinity;
                return status;
            });
        var mesh = new TriangleMeshShape([new(-1, 0, -1), new(-1, 0, 1), new(1, 0, -1)], [0, 1, 2]);
        var local = world.AddStatic(mesh, Pose.Identity);
        remote = world.AddStatic(mesh, Pose.At(new(32, 0, 0)));
        using var view = world.CreateQueryViewExcludingStatics([remote]);
        var captured = new List<StaticHandle>();
        using (var read = world.AcquireQueryReadLease())
            Assert.Equal(PhysicsEvidenceStatus.Unresolved, world.CaptureStaticEvidence(read, new(-2), new(2), 1, Visit));
        Assert.Empty(captured);

        using var viewRead = ((IPhysicsQueryLeaseSource)view).AcquireQueryReadLease();
        Assert.Equal(PhysicsEvidenceStatus.Complete,
            ((IPhysicsStaticEvidence)view).CaptureStaticEvidence(viewRead, new(-2), new(2), 1, Visit));
        Assert.Equal(local, Assert.Single(captured));

        bool Visit(in PhysicsEvidenceFace face, ReadOnlySpan<PhysicsEvidencePoint> points)
        {
            captured.Add(face.Static);
            return true;
        }
    }

    [Theory, Trait("Category", "Native")]
    [InlineData(18, PhysicsEvidenceStatus.Complete)]
    [InlineData(17, PhysicsEvidenceStatus.CapacityExceeded)]
    public void OneCellCaptureIncludesTheFullRegionMeshBoundary(int limit, PhysicsEvidenceStatus expectedStatus)
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        var translation = new Vector3(8, 2, -96);
        const int side = 64, cell = 48;
        StaticHandle owner = world.AddStatic(RegionMesh(side), Pose.At(translation));
        using var lease = world.AcquireQueryReadLease();
        var visited = new HashSet<int>();
        var lower = new Vector3(cell, -1, cell) + translation;
        var upper = new Vector3(cell + 1, 1, cell + 1) + translation;

        Assert.Equal(expectedStatus, world.CaptureStaticEvidence(lease, lower, upper, limit, Visit));
        if (expectedStatus == PhysicsEvidenceStatus.CapacityExceeded)
        {
            Assert.Empty(visited);
            return;
        }

        var expected = new HashSet<int>();
        for (int z = cell - 1; z <= cell + 1; z++)
            for (int x = cell - 1; x <= cell + 1; x++)
            {
                int first = 2 * (z * side + x);
                expected.Add(first);
                expected.Add(first + 1);
            }
        Assert.Equal(expected.Order(), visited.Order());

        bool Visit(in PhysicsEvidenceFace face, ReadOnlySpan<PhysicsEvidencePoint> vertices)
        {
            Assert.Equal(owner, face.Static);
            Assert.Equal(PhysicsEvidenceKind.Triangle, face.Kind);
            Assert.Equal(3, vertices.Length);
            Assert.True(visited.Add(face.Feature));
            return true;
        }
    }

    [Fact, Trait("Category", "Native")]
    public void MapCaptureReturnsEveryFaceAcrossElevenCompleteRegions()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        const int side = 64, regions = 11, facesPerRegion = side * side * 2;
        var mesh = RegionMesh(side);
        var owners = new HashSet<StaticHandle>();
        for (int region = 0; region < regions; region++)
            owners.Add(world.AddStatic(mesh, Pose.At(new(region * side, 0, 0))));
        using var lease = world.AcquireQueryReadLease();
        var captured = new HashSet<(StaticHandle Owner, int Feature)>();

        Assert.Equal(PhysicsEvidenceStatus.Complete, world.CaptureStaticEvidence(lease, new(0, -1, 0),
            new(regions * side, 1, side), regions * facesPerRegion, Visit));
        Assert.Equal(regions * facesPerRegion, captured.Count);

        bool Visit(in PhysicsEvidenceFace face, ReadOnlySpan<PhysicsEvidencePoint> points)
        {
            Assert.Contains(face.Static, owners);
            Assert.Equal(0, face.Leaf);
            Assert.Equal(PhysicsEvidenceKind.Triangle, face.Kind);
            Assert.InRange(face.Feature, 0, facesPerRegion - 1);
            Assert.True(captured.Add((face.Static, face.Feature)));
            return true;
        }
    }

    private static TriangleMeshShape RegionMesh(int side)
    {
        int row = side + 1;
        var vertices = new Vector3[row * row];
        for (int z = 0; z < row; z++)
            for (int x = 0; x < row; x++)
                vertices[z * row + x] = new(x, 0, z);

        var indices = new int[side * side * 6];
        for (int z = 0; z < side; z++)
            for (int x = 0; x < side; x++)
            {
                int a = z * row + x;
                int start = (z * side + x) * 6;
                indices[start] = a;
                indices[start + 1] = a + row;
                indices[start + 2] = a + 1;
                indices[start + 3] = a + 1;
                indices[start + 4] = a + row;
                indices[start + 5] = a + row + 1;
            }
        return new(vertices, indices);
    }
}
