using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using BepuPhysics.Collidables;
using KhaozEngine.Native.Interop;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using KhaozEngine.Physics.Bepu;
using Xunit;
using static KhaozEngine.Tests.Physics.CertifiedGeneralSweepFixture;
using static KhaozEngine.Tests.Physics.InstalledPoseOracle;

namespace KhaozEngine.Tests.Physics;

[Collection("AllocSensitive")]
public sealed class CertifiedHullSweepTests
{
    internal static ConvexHullShape Tetrahedron() => new([Vector3.Zero, new(2, 0, 0), new(0, 2, 0), new(0, 0, 2)]);

    [Fact]
    [Trait("Category", "PhysicsParity")]
    public void HullTetrahedronEmptyAabbCornerIsClear()
    {
        using var world = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        world.AddStatic(Tetrahedron(), Pose.Identity);
        Clear(Read(world, new(1.5f), new(0.125f, 0, 0), length: 0), 0.125f);
    }

    [Fact]
    [Trait("Category", "PhysicsParity")]
    public void HullFaceEdgeVertexAndInteriorUseInstalledTopology()
    {
        using var world = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        ConvexHullShape tetrahedron = Tetrahedron();
        world.AddStatic(tetrahedron, Pose.Identity);
        Vector3 centre = new(-2, 0.75f, 0.25f), delta = new(4, 0, 0);
        var expected = CertifiedSweepExactOracle.HullEntry(tetrahedron, Pose.Identity, centre, 0.25f, 0.5f, delta);
        Assert.InRange(expected.Lower, 1.749999999999, 1.75);
        Assert.InRange(expected.Upper, 1.75, 1.750000000001);
        CapsuleSweepResult face = Read(world, centre, delta);
        HitContains(face, 1.75, 1.75);
        foreach (Vector3 point in new[] { new Vector3(1, -0.25f, 0), new(-0.25f, 0, 0), new(0.25f) })
            HitContains(Read(world, point, Vector3.Zero, length: 0), 0, 0);
    }

    [Fact]
    [Trait("Category", "PhysicsParity")]
    public void HullIsolatedVertexTangencyAtOneThirdCannotBeSampledAway()
    {
        using var world = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        var hull = new ConvexHullShape([Vector3.Zero, new(2, 2, 0), new(2, 0, 2), new(2, 2, 2)]);
        world.AddStatic(hull, Pose.Identity);
        Vector3 centre = new(-1, -0.25f, 0), delta = new(3, 0, 0);
        var expected = CertifiedSweepExactOracle.HullEntry(hull, Pose.Identity, centre, 0.25f, 0, delta);
        Assert.InRange(expected.Lower, 0.999999999999, 1);
        Assert.InRange(expected.Upper, 1, 1.000000000001);
        CapsuleSweepResult isolatedTangent = Read(world, centre, delta, length: 0);
        HitContains(isolatedTangent, 1, 1);
    }

    [Fact]
    [Trait("Category", "PhysicsParity")]
    public void FarHullAndMobilityExclusionsNoLongerPoisonClear()
    {
        using var world = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        StaticHandle far = world.AddStatic(Tetrahedron(), Pose.At(new(100, 0, 0)));
        Vector3 start = new(-2, 0.75f, 0.25f), delta = new(4, 0, 0);
        Clear(Read(world, start, delta), 4);
        world.AddDynamic(Tetrahedron(), Pose.Identity, new DynamicBodyDescription(1));
        HitContains(Read(world, start, delta, filter: QueryFilter.DynamicsOnly), 1.75, 1.75);
        Clear(Read(world, start, delta, filter: QueryFilter.StaticsOnly), 4);
        StaticHandle near = world.AddStatic(Tetrahedron(), Pose.Identity);
        using var excluded = world.CreateQueryViewExcludingStatics([near, far]);
        using var included = world.CreateQueryViewExcludingStatics([]);
        using IPhysicsQueryLease lease = ((IPhysicsQueryLeaseSource)excluded).AcquireQueryReadLease();
        var dimensions = new CapsuleQueryDimensions(0.25f, 1);
        Clear(((IPhysicsCapsuleGeometryQueries)excluded).SweepCapsuleCertified(dimensions, Pose.At(start), delta, QueryFilter.StaticsOnly), 4);
        HitContains(((IPhysicsCapsuleGeometryQueries)included).SweepCapsuleCertified(dimensions, Pose.At(start), delta, QueryFilter.StaticsOnly), 1.75, 1.75);
        lease.AssertCurrent();
    }

    [Fact]
    public void HullUncertainTopologyAndLateUnresolvedLeafRefuseAtomically()
    {
        using var world = new BepuPhysicsWorld(Vector3.Zero);
        StaticHandle early = world.AddStatic(new BoxShape(new(0.5f)), Pose.Identity);
        StaticHandle handle = world.AddStatic(Tetrahedron(), Pose.Identity);
        using IPhysicsQueryLease lease = world.AcquireQueryReadLease();
        CapsuleSweepResult Query() => world.SweepCapsuleCertified(new CapsuleQueryDimensions(0.25f, 1), Pose.Identity, Vector3.UnitX);
        HitContains(Query(), 0, 0);
        var candidates = ConcurrentReadGateTests.Gate(world).ScratchPool.Constructed()[0].SweepCandidates.Idle!;
        Assert.Equal(2, candidates.Count);
        Assert.Equal(Static(world, early).Handle.Value, candidates[0].StaticHandle.Value);
        var native = Static(world, handle);
        ref Compound compound = ref Sim(world).Shapes.GetShape<Compound>(native.Shape.Index);
        ref ConvexHull hull = ref Sim(world).Shapes.GetShape<ConvexHull>(compound.Children[0].ShapeIndex.Index);
        HullVertexIndex saved = hull.FaceVertexIndices[0];
        hull.FaceVertexIndices[0] = new HullVertexIndex { BundleIndex = ushort.MaxValue, InnerIndex = ushort.MaxValue };
        CapsuleSweepResult malformed = Query();
        Assert.Equal(default(CapsuleSweepResult), malformed);
        hull.FaceVertexIndices[0] = saved;
        HitContains(Query(), 0, 0);
        var captures = world.InstalledSweepStaticsForTests;
        InstalledSweepGeometry geometry = captures[handle.Value]!;
        Assert.True(geometry.TryPose(geometry.ParentPose, out var savedMap));
        var uncertain = savedMap.WithXForTests(new FeaturePoint(FeatureNumber.Enclosed(GeometryInterval.Enclose(-1, 1)), FeatureNumber.Exact(0), FeatureNumber.Exact(0)));
        geometry.PublishPose(geometry.ParentPose, geometry.LeafPose, uncertain);
        Assert.Equal(default(CapsuleSweepResult), Query());
        var overflowing = uncertain.WithXForTests(new FeaturePoint(FeatureNumber.Exact(double.Epsilon), FeatureNumber.Exact(0), FeatureNumber.Exact(0)));
        geometry.PublishPose(geometry.ParentPose, geometry.LeafPose, overflowing);
        Assert.Equal(default(CapsuleSweepResult), Query());
        SweepExactWorkspace failed = ConcurrentReadGateTests.Gate(world).ScratchPool.Constructed()[0].GeneralSweeps.Idle!.Exact;
        Assert.False(failed.IsResolved);
        Assert.InRange(failed.Checkpoint, 1, SweepExactWorkspace.MaximumNumbers - 1);
        geometry.PublishPose(geometry.ParentPose, geometry.LeafPose, savedMap);
        HitContains(Query(), 0, 0);
        lease.AssertCurrent();
    }

    [Fact]
    public unsafe void HullMalformedCaptureAndGeneralCompoundsRemainRefused()
    {
        int fault = 0;
        bool observed = false;
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default with { Gravity = Vector3.Zero }, Intercept);
        world.AddStatic(Tetrahedron(), Pose.Identity);
        Vector3 start = new(-2, 0.75f, 0.25f), delta = new(4, 0, 0);
        HitContains(Read(world, start, delta), 1.75, 1.75);
        foreach (int defect in new[] { 1, 2 })
        {
            fault = defect;
            observed = false;
            world.InvalidateProofCaptureForTests();
            Refused(Read(world, start, delta));
            Assert.True(observed);
            fault = 0;
            world.InvalidateProofCaptureForTests();
            HitContains(Read(world, start, delta), 1.75, 1.75);
        }
        world.AddStatic(new CompoundShape([new(OverFaceCapHull(), Pose.Identity),
            new(new BoxShape(new(0.5f)), Pose.At(new(3, 0, 0)))]), Pose.At(new(100, 0, 0)));
        Refused(Read(world, start, delta));

        int Intercept(bool shape, uint kind, void* payload, int status, ref khaoz_counts counts)
        {
            if (!shape || fault == 0 || payload == null || status != 0) return status;
            if (fault == 1 && kind == (uint)khaoz_geometry_kind.KHAOZ_GEOMETRY_FACE && counts.written > 0)
            {
                ((khaoz_geometry_face*)payload)->first_vertex = uint.MaxValue;
                observed = true;
            }
            if (fault == 2 && kind == (uint)khaoz_geometry_kind.KHAOZ_GEOMETRY_VERTEX && counts.written > 1)
            {
                var vertices = new Span<khaoz_geometry_vertex>(payload, checked((int)counts.written));
                vertices[0].feature_id = vertices[1].feature_id;
                observed = true;
            }
            return status;
        }
    }

    [Fact]
    public void HullPolygonFacesAndNonRigidPoseKeepFiniteFeatureDistance()
    {
        var points = new Vector3[8];
        for (int i = 0; i < points.Length; i++)
            points[i] = new((i & 1) == 0 ? -0.5f : 0.5f, (i & 2) == 0 ? -0.25f : 0.25f, (i & 4) == 0 ? -0.125f : 0.125f);

        using var identity = (JoltPhysicsWorld)PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        StaticHandle handle = identity.AddStatic(new ConvexHullShape(points), Pose.Identity);
        var leaf = Assert.Single(identity.CopyLiveLeafBounds());
        Assert.Equal((ulong)handle.Value, leaf.logical_id);
        var faces = identity.CopyShapeFaces(leaf.shape);
        var vertices = identity.CopyShapeVertices(leaf.shape);
        Assert.Equal(6, faces.Length);
        var corners = new HashSet<Vector3>();
        var edges = new HashSet<(uint, uint)>();
        foreach (var face in faces)
        {
            Assert.Equal(4u, face.vertex_count);
            for (uint i = 0; i < face.vertex_count; i++)
            {
                var current = vertices[face.first_vertex + i];
                var next = vertices[face.first_vertex + (i + 1) % face.vertex_count];
                corners.Add(new(current.position.x, current.position.y, current.position.z));
                edges.Add((Math.Min(current.feature_id, next.feature_id), Math.Max(current.feature_id, next.feature_id)));
            }
        }
        Assert.Equal(8, corners.Count);
        Assert.True(corners.SetEquals(points));
        Assert.Equal(12, edges.Count);
        HitContains(Read(identity, new(-2, 0, 0), new(4, 0, 0)), 1.25, 1.25);
        Clear(Read(identity, new(0.6875f, 0.4375f, 0), new(0, 0, 0.0625f), length: 0), 0.0625f);

        using var tilted = (JoltPhysicsWorld)PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        var pose = new Pose(new(0.28660256f, 0.2f, 0), new(0, 0, 0.5f, 0.8660254f));
        StaticHandle owner = tilted.AddStatic(new ConvexHullShape(points), pose);
        var represented = Assert.Single(tilted.CopyLiveLeafBounds());
        Assert.Equal((ulong)owner.Value, represented.logical_id);
        Assert.Equal(0f, Assert.Single(tilted.CopyShapeLeaves(represented.shape)).convex_radius);
        V[] mapped = CertifiedSweepExactOracle.MapInstalledHullVertices(tilted, represented);
        Assert.Equal(8, mapped.Distinct().Count());
        R minimumZ = mapped.Select(point => point.Z).Aggregate((a, b) => a < b ? a : b);
        var polygons = tilted.CopyShapeFaces(represented.shape)
            .Select(face => mapped.AsSpan(checked((int)face.first_vertex), checked((int)face.vertex_count)).ToArray());
        var front = Assert.Single(polygons, polygon => polygon.All(point => point.Z == minimumZ));

        Vector3 centre = pose.Position + Vector3.Transform(new Vector3(0.0625f, 0.03125f, -1), pose.Orientation);
        Vector3 delta = new(0, 0, 2);
        foreach (float length in new[] { 0f, 0.6f })
        {
            var entry = CertifiedSweepExactOracle.SupportingFaceEntry(centre, delta, 0.0625f, length, mapped, front);
            Assert.Equal((0.8125, 0.8125), entry);
            HitContains(Read(tilted, centre, delta, 0.0625f, length), entry.Lower, entry.Upper);
            HitContains(Read(tilted, centre, delta, 0.0625f, length, useDimensions: true), entry.Lower, entry.Upper);
        }
    }

    [Theory]
    [InlineData(256, 257)]
    public void HullInstalledCapBoundariesRefuseWithoutPublishingAPrefix(int cap, int over)
    {
        WithFaceCapHull(false, (world, shape, hull) =>
        {
            Assert.Equal(cap, hull.FaceToVertexIndicesStart.Length);
            Assert.True(CapsuleSweepGeometry.TryCaptureHull(Sim(world).Shapes, shape, out _));
            Refused(Read(world, new(-10, 0, 0), new(20, 0, 0)));
        });
        WithFaceCapHull(true, (world, shape, hull) =>
        {
            Assert.Equal(over, hull.FaceToVertexIndicesStart.Length);
            Assert.False(CapsuleSweepGeometry.TryCaptureHull(Sim(world).Shapes, shape, out _));
            Refused(Read(world, new(-10, 0, 0), new(20, 0, 0)));
        });
    }

    static int ReferencedHullVertices(in ConvexHull hull)
    {
        var vertices = new HashSet<int>();
        for (int i = 0; i < hull.FaceVertexIndices.Length; i++)
            vertices.Add(hull.FaceVertexIndices[i].BundleIndex * Vector<float>.Count + hull.FaceVertexIndices[i].InnerIndex);
        return vertices.Count;
    }

    internal static void WithFaceCapHull(bool over,
        Action<BepuPhysicsWorld, TypedIndex, ConvexHull> inspect)
    {
        // A closed n-prism has n+2 faces, 2n vertices and 6n face indices.
        // n=254 attains all three policy caps without malformed topology.
        var points = new Vector3[508];
        for (int i = 0; i < 254; i++)
        {
            float angle = i * (2 * MathF.PI / 254);
            float x = 8 * MathF.Cos(angle), z = 8 * MathF.Sin(angle);
            points[i * 2] = new(x, -1, z);
            points[i * 2 + 1] = new(x, 1, z);
        }
        using var world = new BepuPhysicsWorld(Vector3.Zero);
        StaticHandle handle = world.AddStatic(new ConvexHullShape(points), Pose.Identity);
        var shapes = Sim(world).Shapes;
        TypedIndex root = Static(world, handle).Shape;
        TypedIndex leaf = shapes.GetShape<Compound>(root.Index).Children[0].ShapeIndex;
        ref ConvexHull hull = ref shapes.GetShape<ConvexHull>(leaf.Index);
        ConvexHull saved = hull;
        var pool = world.PoolForTests;
        BepuUtilities.Memory.Buffer<int> starts = default;
        try
        {
            Assert.Equal(256, saved.FaceToVertexIndicesStart.Length);
            Assert.Equal(508, ReferencedHullVertices(saved));
            Assert.Equal(1524, saved.FaceVertexIndices.Length);
            if (over)
            {
                pool.Take<int>(257, out starts);
                saved.FaceToVertexIndicesStart.CopyTo(0, starts, 0, 256);
                starts[256] = 1524;
                hull.FaceToVertexIndicesStart = starts.Slice(257);
            }
            inspect(world, root, hull);
        }
        finally
        {
            hull = saved;
            if (starts.Allocated) pool.Return(ref starts);
        }
    }

    [Fact]
    public void HullClosedPathAndTangentialMotionUseSharedContract()
    {
        using var world = (JoltPhysicsWorld)PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        StaticHandle owner = world.AddStatic(Tetrahedron(), Pose.Identity);
        foreach (Vector3 delta in new[] { Vector3.Zero, new Vector3(0, 0.125f, 0), new(-0.125f, 0, 0) })
        {
            HitContains(Read(world, new(-0.25f, 0.5f, 0.5f), delta, length: 0), 0, 0);
            HitContains(Read(world, new(-0.25f, 0.5f, 0.5f), delta, length: 0, filter: QueryFilter.All with { CullBackFaces = true }), 0, 0);
        }
        var leaf = Assert.Single(world.CopyLiveLeafBounds());
        Assert.Equal((ulong)owner.Value, leaf.logical_id);
        Assert.Equal(0f, Assert.Single(world.CopyShapeLeaves(leaf.shape)).convex_radius);
        Vector3 outside = new(MathF.BitDecrement(-0.25f), 0.5f, 0.5f), tangent = new(0, 0.125f, 0);
        CertifiedSweepExactOracle.AssertSeparatedByPlane(CertifiedSweepExactOracle.MapInstalledHullVertices(world, leaf),
            outside, tangent, 0.25f, V.UnitX);
        Clear(Read(world, outside, tangent, length: 0), 0.125f);
        HitContains(Read(world, new(-1.25f, 0.5f, 0.5f), Vector3.UnitX, length: 0), 1, 1);
    }
}
