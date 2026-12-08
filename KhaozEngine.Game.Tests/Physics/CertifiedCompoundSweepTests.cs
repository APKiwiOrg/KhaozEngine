using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Native.Interop;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using Xunit;
using CompoundChild = KhaozEngine.Physics.CompoundChild;
using static KhaozEngine.Tests.Physics.CertifiedGeneralSweepFixture;
using static KhaozEngine.Tests.Physics.InstalledPoseOracle;

namespace KhaozEngine.Tests.Physics;

public sealed class CertifiedCompoundSweepTests
{
    internal static readonly Quaternion Cyclic = new(0.5f, 0.5f, 0.5f, 0.5f);
    internal static readonly BoxShape Box = new(new(0.5f, 0.25f, 0.125f));
    internal static CompoundChild[] Pair() => [new(Box, new(Vector3.Zero, Cyclic)),
        new(CertifiedHullSweepTests.Tetrahedron(), Pose.At(new(2, 0, 0)))];
    [Fact]
    [Trait("Category", "NativePhysics")]
    public void CompoundDescendantsMatchSplitInstalledGeometry()
    {
        using var split = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        using var compound = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        using var reversed = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        var children = Pair();
        foreach (var child in children) split.AddStatic(child.Shape, child.Local);
        compound.AddStatic(new CompoundShape(children), Pose.Identity);
        Array.Reverse(children);
        reversed.AddStatic(new CompoundShape(children), Pose.Identity);
        CapsuleSweepResult expected = Read(split, new(-2, 0, 0), new(8, 0, 0));
        HitContains(expected, 1.625, 1.625);
        SameBits(expected, Read(compound, new(-2, 0, 0), new(8, 0, 0)));
        SameBits(expected, Read(reversed, new(-2, 0, 0), new(8, 0, 0)));
    }

    [Fact]
    [Trait("Category", "NativePhysics")]
    public void SupportedHullAndBoxCompoundAtRemoteRootCertifiesCompleteHit()
    {
        using var world = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        world.AddStatic(CertifiedHullSweepTests.Tetrahedron(), Pose.Identity);
        Vector3 start = new(-2, 0.75f, 0.25f), delta = new(4, 0, 0);
        var expected = Read(world, start, delta);
        HitContains(expected, 1.75, 1.75);
        world.AddStatic(new CompoundShape([new(CertifiedHullSweepTests.Tetrahedron(), Pose.Identity),
            new(new BoxShape(new(0.5f)), Pose.At(new(3, 0, 0)))]), Pose.At(new(100, 0, 0)));
        SameBits(expected, Read(world, start, delta));
        HitContains(Read(world, start + new Vector3(100, 0, 0), delta), 1.75, 1.75);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NestedSeamCompoundUsesActualFlattenedChildPoses(bool rigid)
    {
        using var world = (JoltPhysicsWorld)PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        Pose parent = new(new(3, 2, -4), Cyclic);
        Pose local = new(new(0.25f, 0.5f, -0.125f), rigid ? Cyclic : new(0, 0, 0.5f, 0.8660254f));
        var inner = new CompoundShape([new(Box, Pose.Identity),
            new(CertifiedHullSweepTests.Tetrahedron(), Pose.At(new(10, 0, 0)))]);
        var handle = world.AddStatic(new CompoundShape([new(inner, local)]), parent);
        Pose boxWorld = Compose(parent, local);
        Pose hullLocal = Compose(local, Pose.At(new(10, 0, 0)));
        Pose hullCentre = hullLocal with
        {
            Position = hullLocal.Position + Vector3.Transform(new Vector3(0.5f), hullLocal.Orientation),
        };
        Pose hullWorld = Compose(parent, hullCentre);
        var leaves = world.CopyLiveLeafBounds();
        Assert.Equal(2, leaves.Length);
        Assert.All(leaves, leaf => Assert.Equal((ulong)handle.Value, leaf.logical_id));
        var boxPose = CertifiedSweepLifetimeTests.InstalledPose(leaves[0].pose);
        var hullPose = CertifiedSweepLifetimeTests.InstalledPose(leaves[1].pose);
        Assert.Equal(boxWorld, boxPose);
        Assert.Equal(hullWorld, hullPose);
        Vector3 start = boxWorld.Position + new Vector3(-2, 0, 0), delta = new(4, 0, 0);
        var oracle = CertifiedSweepExactOracle.RepresentedBoxEntry(Box.HalfExtents, boxWorld.Position,
            InstalledPoseOracle.JoltRepresented(boxWorld.Orientation), start, 0.25f, 0, delta);
        var result = Read(world, start, delta, length: 0);
        if (rigid)
        {
            Assert.True(oracle.Lower <= 1.5 && 1.5 <= oracle.Upper);
            HitContains(result, 1.5, 1.5);
        }
        else
        {
            var nativeBox = Assert.Single(world.CopyShapeLeaves(leaves[0].shape), leaf => leaf.leaf_id == 0);
            Vector3 nativeHalf = new(nativeBox.parameters.x, nativeBox.parameters.y, nativeBox.parameters.z);
            Assert.Equal(Box.HalfExtents, nativeHalf);
            Assert.Equal(0f, nativeBox.convex_radius);
            V[] box = CertifiedSweepExactOracle.MapInstalledBoxCorners(nativeHalf, boxPose);
            var entry = CertifiedSweepExactOracle.SupportingFaceEntry(start, delta, 0.25f, 0, box,
                [box[0], box[1], box[3], box[2]]);
            Assert.InRange(entry.Lower, 1.624999, 1.625001);
            Assert.InRange(entry.Upper, 1.624999, 1.625001);
            CertifiedSweepExactOracle.AssertSeparatedByPlane(CapturedHull(world, leaves[1]), start, delta, 0.25f, V.UnitZ);
            HitContains(result, entry.Lower, entry.Upper);
        }

        static Pose Compose(Pose first, Pose second) => new(
            first.Position + Vector3.Transform(second.Position, first.Orientation),
            Quaternion.Concatenate(second.Orientation, first.Orientation));
    }

    [Fact]
    [Trait("Category", "NativePhysics")]
    public void CompoundHitZeroCannotHideARefusedDescendant()
    {
        using var jolt = (JoltPhysicsWorld)PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        jolt.AddStatic(new CompoundShape([
            new(Box, new(Vector3.Zero, Cyclic)),
            new(new SphereShape(0.5f), Pose.At(new(3, 0, 0))),
        ]), Pose.Identity);
        using var view = (JoltQueryView)jolt.CreateQueryViewExcludingStatics([]);
        var capsule = new CapsuleQueryDimensions(0.25f, 0);
        var filter = QueryFilter.StaticsOnly;
        var span = 4 * Vector3.UnitX;
        HitContains(view.SweepCapsuleCertified(capsule, Pose.Identity, span, filter), 0, 0);
        var first = jolt.SweepWithBudgetForTests(view, capsule, Pose.Identity, Vector3.UnitX,
            filter, 1, out var firstWork);
        HitContains(first, 0, 0);
        Assert.Equal(1, firstWork.Descendants);
        Assert.False(firstWork.Exhausted);
        var exhausted = jolt.SweepWithBudgetForTests(view, capsule, Pose.Identity, span, filter, 1, out var allWork);
        Refused(exhausted);
        Assert.Equal(1, allWork.Descendants);
        Assert.True(allWork.Exhausted);
    }

    [Fact]
    public void CompoundMeshChildRemainsAnInstallationRefusal()
    {
        using var world = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        var mesh = new TriangleMeshShape([Vector3.Zero, Vector3.UnitX, Vector3.UnitZ], [0, 1, 2]);
        Assert.Throws<NotSupportedException>(() => world.AddStatic(new CompoundShape([new(mesh, Pose.Identity)]), Pose.Identity));
    }

    [Fact]
    [Trait("Category", "NativePhysics")]
    public void CompoundClosedStationaryAndTangentialEventsMatchSplitLeaves()
    {
        foreach (int representation in new[] { 0, 1, 2 })
        {
            using var world = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
            var children = Pair();
            children[1] = children[1] with { Local = Pose.At(new(100, 0, 0)) };
            if (representation == 0) foreach (var child in children) world.AddStatic(child.Shape, child.Local);
            else
            {
                if (representation == 2) Array.Reverse(children);
                world.AddStatic(new CompoundShape(children), Pose.Identity);
            }
            foreach (Vector3 delta in new[] { Vector3.Zero, Vector3.UnitY, -Vector3.UnitX })
                HitContains(Read(world, new(-0.375f, 0, 0), delta), 0, 0);
            Clear(Read(world, new(MathF.BitDecrement(-0.375f), 0, 0), new(0, 0.125f, 0)), 0.125f);
            HitContains(Read(world, new(-1.375f, 0, 0), Vector3.UnitX), 1, 1);
            HitContains(Read(world, Vector3.Zero, Vector3.Zero), 0, 0);
            HitContains(Read(world, new(98, 0.75f, 0.25f), new(4, 0, 0)), 1.75, 1.75);
        }
    }

    [Fact]
    public void CompoundHullKeepsTheSplitEntryAndProvesTheSeparatedPathClear()
    {
        using var split = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        using var compound = (JoltPhysicsWorld)PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        var shape = CancellationShape("hull", 0.25f);
        Pose child = Pose.Identity with { Orientation = Cyclic };
        split.AddStatic(shape, child);
        var initial = compound.AddStatic(new CompoundShape([new(shape, child),
            new(Box, Pose.At(new(100, 0, 0)))]), Pose.Identity);
        Vector3 start = new(-2, 0, 0), motion = new(4, 0, 0);
        var expected = Read(split, start, motion, length: 0);
        HitContains(expected, 1.5, 1.5);
        SameBits(expected, Read(compound, start, motion, length: 0));
        compound.RemoveStatic(initial);

        var owner = compound.AddStatic(new CompoundShape([new(CancellationShape("hull", 1024), Pose.At(new(1024, 0, 0))),
            new(Box, Pose.At(new(100, 0, 0)))]), Pose.Identity);
        Vector3 outside = new(-0.25001f, 0, 0), tangent = new(0, 0, 0.125f);
        AssertCompoundSeparatedByXPlane(compound, owner, outside, tangent);
        Clear(Read(compound, outside, tangent, length: 0), 0.125f);
    }

    [Fact]
    public void CompoundBoxContainsTheSplitEntryAndProvesTheSeparatedPathClear()
    {
        using var split = (JoltPhysicsWorld)PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        using var compound = (JoltPhysicsWorld)PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        var shape = new BoxShape(new(0.25f));
        Pose child = new(Vector3.Zero, Cyclic);
        split.AddStatic(shape, child);
        StaticHandle initial = compound.AddStatic(new CompoundShape([new(shape, child),
            new(Box, Pose.At(new(100, 0, 0)))]), Pose.Identity);
        Vector3 start = new(-2, 0, 0), motion = new(4, 0, 0);
        AssertInstalledEntry(split);
        AssertInstalledEntry(compound);
        compound.RemoveStatic(initial);

        var owner = compound.AddStatic(new CompoundShape([new(new BoxShape(new(1024)), Pose.At(new(1024, 0, 0))),
            new(Box, Pose.At(new(100, 0, 0)))]), Pose.Identity);
        Vector3 outside = new(-0.25001f, 0, 0), tangent = new(0, 0, 0.125f);
        AssertCompoundSeparatedByXPlane(compound, owner, outside, tangent);
        Clear(Read(compound, outside, tangent, length: 0), 0.125f);

        void AssertInstalledEntry(JoltPhysicsWorld world)
        {
            var row = Assert.Single(world.CopyLiveLeafBounds(), leaf => leaf.leaf_id == 0);
            var installed = Assert.Single(world.CopyShapeLeaves(row.shape), leaf => leaf.leaf_id == row.leaf_id);
            var half = new Vector3(installed.parameters.x, installed.parameters.y, installed.parameters.z);
            Assert.Equal(shape.HalfExtents, half);
            Assert.Equal(0f, installed.convex_radius);
            V[] corners = CertifiedSweepExactOracle.MapInstalledBoxCorners(half, CertifiedSweepLifetimeTests.InstalledPose(row.pose));
            var entry = CertifiedSweepExactOracle.SupportingFaceEntry(start, motion, 0.25f, 0,
                corners, [corners[0], corners[1], corners[3], corners[2]]);
            Assert.Equal((1.5, 1.5), entry);
            HitContains(Read(world, start, motion, length: 0), entry.Lower, entry.Upper);
        }
    }

    static V[] CapturedHull(JoltPhysicsWorld world, in khaoz_leaf_bounds leaf)
    {
        uint id = leaf.leaf_id;
        var captured = CertifiedSweepExactOracle.MapInstalledHullVertices(world, leaf);
        V[] selected = world.CopyShapeFaces(leaf.shape).Where(face => face.leaf_id == id)
            .SelectMany(face => captured.AsSpan(checked((int)face.first_vertex), checked((int)face.vertex_count)).ToArray()).ToArray();
        Assert.NotEmpty(selected);
        return selected;
    }

    static void AssertCompoundSeparatedByXPlane(JoltPhysicsWorld world, StaticHandle owner, Vector3 start, Vector3 motion)
    {
        var rows = world.CopyLiveLeafBounds();
        Assert.Equal(2, rows.Length);
        Assert.All(rows, row => Assert.Equal((ulong)owner.Value, row.logical_id));
        foreach (var row in rows)
        {
            var leaf = Assert.Single(world.CopyShapeLeaves(row.shape), leaf => leaf.leaf_id == row.leaf_id);
            Assert.Equal(0f, leaf.convex_radius);
            V[] vertices = leaf.kind == (uint)khaoz_shape_kind.KHAOZ_SHAPE_HULL
                ? CapturedHull(world, row)
                : CertifiedSweepExactOracle.MapInstalledBoxCorners(
                    new(leaf.parameters.x, leaf.parameters.y, leaf.parameters.z), CertifiedSweepLifetimeTests.InstalledPose(row.pose));
            CertifiedSweepExactOracle.AssertSeparatedByPlane(vertices, start, motion, 0.25f, V.UnitX);
        }
    }

    [Theory]
    [InlineData("sphere")]
    [InlineData("capsule")]
    [InlineData("cylinder")]
    public void CompoundChildrenRetainTheirLeafProofAndRigidCancellationRefusal(string family)
    {
        using var split = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        using var compound = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        AssertCompoundChildProofAndCancellation(split, compound, family);
    }

    static void AssertCompoundChildProofAndCancellation(IPhysicsWorld split, IPhysicsWorld compound, string family)
    {
        var shape = CancellationShape(family, 0.25f);
        Pose child = CertifiedCurvedSweepTests.Centred(family, 1, Cyclic);
        split.AddStatic(shape, child);
        var handle = compound.AddStatic(new CompoundShape([new(shape, child), new(Box, Pose.At(new(100, 0, 0)))]), Pose.Identity);
        var expected = Read(split, new(-2, 0, 0), new(4, 0, 0), length: 0);
        HitContains(expected, 1.5, 1.5);
        SameBits(expected, Read(compound, new(-2, 0, 0), new(4, 0, 0), length: 0));
        compound.RemoveStatic(handle);
        Pose large = CertifiedCurvedSweepTests.Centred(family, 1, Quaternion.Identity, new(1024, 0, 0));
        compound.AddStatic(new CompoundShape([new(CancellationShape(family, 1024), large),
            new(Box, Pose.At(new(100, 0, 0)))]), Pose.Identity);
        Refused(Read(compound, new(-0.25001f, 0, 0), new(0, 0, 0.125f), length: 0));
    }

    static PhysicsShape CancellationShape(string family, float radius)
    {
        if (family == "box") return new BoxShape(new(radius));
        if (family != "hull") return CertifiedCurvedSweepTests.Shape(family, radius);
        var points = new Vector3[8];
        for (int i = 0; i < points.Length; i++)
            points[i] = new((i & 1) == 0 ? -radius : radius, (i & 2) == 0 ? -radius : radius,
                (i & 4) == 0 ? -radius : radius);
        return new ConvexHullShape(points);
    }

}
