using System;
using System.Numerics;
using KhaozEngine.Native.Interop;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using Xunit;

namespace KhaozEngine.Tests.Physics.Jolt;

public sealed class InstalledShapeQueryTests
{
    private static Pose At(float y) => new(new Vector3(0, y, 0), Quaternion.Identity);

    [Fact]
    public void OrdinaryAndSelectedQueriesHonorFilters()
    {
        using JoltPhysicsWorld world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        var deck = new BoxShape(new Vector3(1, 0.15f, 1));
        var center = new Vector3(20f, 3.019f, 20f);
        StaticHandle first = world.AddStatic(deck, new Pose(center, Quaternion.Identity));
        StaticHandle second = world.AddStatic(deck, new Pose(center, Quaternion.Identity));

        Assert.True(world.Raycast(center, -Vector3.UnitY, 4, out RayHit inside));
        Assert.Equal(0, inside.Distance);
        Assert.Equal(center, inside.Point);
        Span<ColumnSurface> surfaces = stackalloc ColumnSurface[8];
        Assert.Equal(1, new PhysicsColumnProbe(world).Sample(center.X, center.Z, surfaces));
        Assert.Equal(3.169f, surfaces[0].Height, 3);
        Assert.True(float.IsPositiveInfinity(surfaces[0].Headroom));

        Vector3 above = center + 2 * Vector3.UnitY;
        Assert.True(world.Raycast(above, -Vector3.UnitY, 4, out RayHit nearest, QueryFilter.StaticsOnly));
        Assert.Equal(first, nearest.Body);
        Assert.False(world.Raycast(above, -Vector3.UnitY, 4, out _, QueryFilter.DynamicsOnly));

        using IPhysicsWorldQueryView view = ((IPhysicsWorld)world).CreateQueryViewExcludingStatics([first]);
        Assert.Same(world, view.SourceWorld);
        Assert.IsAssignableFrom<IPhysicsConcurrentReadSource>(view);
        Assert.Throws<NotSupportedException>(() => view.RemoveStatic(second));
        Assert.True(view.Raycast(above, -Vector3.UnitY, 4, out RayHit selected));
        Assert.Equal(second, selected.Body);
        Assert.Equal(nearest.Distance, selected.Distance);
        StaticHandle ground = world.AddStatic(deck, new Pose(center - Vector3.UnitY, Quaternion.Identity));
        using IPhysicsWorldQueryView lower = world.CreateQueryViewExcludingStatics([first, second]);
        Assert.True(lower.Raycast(above, -Vector3.UnitY, 4, out RayHit lowerHit));
        Assert.Equal(ground, lowerHit.Body);
        Assert.InRange(lowerHit.Distance - nearest.Distance, 0.999f, 1.001f);
        var overlapCapsule = new CapsuleShape(0.25f, 0.5f);
        Pose overlapPose = Pose.At(center + 0.4f * Vector3.UnitY);
        foreach (Vector3 direction in new[] { -Vector3.UnitY, Vector3.UnitY })
        {
            Assert.True(view.SweepCapsule(overlapCapsule, overlapPose, direction, 1, out SweepHit overlap));
            Assert.Equal(second, overlap.Body);
            Assert.Equal(0, overlap.Distance);
        }

        var baseShape = new BoxShape(new Vector3(1, 0.5f, 1));
        StaticHandle deeper = world.AddStatic(baseShape, At(-0.3f));
        world.AddStatic(baseShape, At(-0.4f));
        var capsule = new CapsuleShape(0.25f, 0.5f);
        Assert.True(world.ComputePenetration(capsule, At(0.5f), out Vector3 mtv));
        Assert.InRange(mtv.Y, 0.199f, 0.201f);
        using IPhysicsWorldQueryView shallowOnly = ((IPhysicsWorld)world).CreateQueryViewExcludingStatics([deeper]);
        Assert.True(shallowOnly.ComputePenetration(capsule, At(0.5f), out Vector3 shallow));
        Assert.InRange(shallow.Y, 0.099f, 0.101f);
    }

    [Fact]
    public void DecodedMeshDriftHasADistinctRefusalAndKeepsTheSceneGeneration()
    {
        using JoltPhysicsWorld world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        StaticHandle existing = world.AddStatic(new BoxShape(Vector3.One), Pose.Identity);
        ulong generation = Assert.Single(world.CopyLiveLeafBounds()).generation;
        var mesh = new TriangleMeshShape(
            [Vector3.Zero, new Vector3(16384, 0, 0), new Vector3(0.00390625f, 0, 4)], [0, 1, 2]);

        var failure = Assert.Throws<PhysicsWorldException>(() => world.AddStatic(mesh, Pose.Identity));
        Assert.Equal(PhysicsWorldFailureReason.ShapeGeometryAuditFailed, failure.Reason);
        Assert.Equal(0u, failure.OperationIndex);
        Assert.Equal((ulong)existing.Value + 1, failure.LogicalId);
        khaoz_leaf_bounds unchanged = Assert.Single(world.CopyLiveLeafBounds());
        Assert.Equal((ulong)existing.Value, unchanged.logical_id);
        Assert.Equal(generation, unchanged.generation);
    }

    [Fact]
    public void FlatCompoundKeepsBaseAlignmentAndPublishesRepresentedLeaves()
    {
        using JoltPhysicsWorld world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        var tippedCylinder = new Pose(new Vector3(2, 0, 0),
            Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2));
        var nested = new CompoundShape(
        [
            new(new CylinderShape(0.25f, 2), tippedCylinder),
            new(new CapsuleShape(0.25f, 0.5f), Pose.At(4 * Vector3.UnitX)),
        ]);
        var compound = new CompoundShape(
        [
            new(nested, Pose.At(Vector3.UnitY)),
            new(new SphereShape(0.5f), Pose.At(-4 * Vector3.UnitX)),
        ]);
        StaticHandle body = world.AddStatic(compound, At(3));

        Assert.True(world.Raycast(new Vector3(1.75f, 6, 0), -Vector3.UnitY, 5, out RayHit cylinder));
        Assert.Equal(body, cylinder.Body);
        Assert.Equal(4.25f, cylinder.Point.Y, 3);
        Assert.False(world.Raycast(new Vector3(2.75f, 6, 0), -Vector3.UnitY, 5, out _));

        khaoz_leaf_bounds[] bounds = world.CopyLiveLeafBounds();
        Assert.Equal(3, bounds.Length);
        Assert.Equal((ulong)body.Value, bounds[0].logical_id);
        Assert.Equal(1f, bounds[0].pose.position.x, 4);
        Assert.Equal(4f, bounds[0].pose.position.y, 4);
        Assert.True(bounds[0].minimum.x <= 0f);
        Assert.True(bounds[0].maximum.x >= 2f);
        khaoz_geometry_leaf[] leaves = world.CopyShapeLeaves(bounds[0].shape);
        Assert.Collection(leaves,
            leaf =>
            {
                Assert.Equal((uint)khaoz_shape_kind.KHAOZ_SHAPE_CYLINDER, leaf.kind);
                Assert.Equal(1f, leaf.pose.position.x, 4);
                Assert.Equal(1f, leaf.pose.position.y, 4);
                Assert.Equal(0f, leaf.convex_radius);
            },
            leaf => Assert.Equal((uint)khaoz_shape_kind.KHAOZ_SHAPE_CAPSULE, leaf.kind),
            leaf => Assert.Equal((uint)khaoz_shape_kind.KHAOZ_SHAPE_SPHERE, leaf.kind));
        world.Step(1f / 60f);
        khaoz_leaf_bounds[] completed = world.ReadCompletedLeafBounds().ToArray();
        Assert.Equal(3, completed.Length);
        Assert.Equal(bounds[0].generation + 1, completed[0].generation);
        Assert.Equal(bounds[0].shape, completed[0].shape);
        Assert.Equal(bounds[0].pose.position.y, completed[0].pose.position.y);
        world.RemoveStatic(body);
        Assert.Empty(world.CopyLiveLeafBounds());
        var stale = Assert.Throws<PhysicsWorldException>(() => world.CopyShapeLeaves(bounds[0].shape));
        Assert.Equal(PhysicsWorldFailureReason.StaleHandle, stale.Reason);
    }

    [Fact]
    public void RecycledStaticIsVisibleThroughAnOldExclusion()
    {
        using JoltPhysicsWorld world = JoltPhysicsWorld.Create(JoltWorldOptions.Default with { BodyCapacity = 1 });
        var box = new BoxShape(Vector3.One);
        StaticHandle old = world.AddStatic(box, Pose.Identity);
        using IPhysicsWorldQueryView view = ((IPhysicsWorld)world).CreateQueryViewExcludingStatics([old]);
        Vector3 start = 3 * Vector3.UnitY;
        Assert.False(view.Raycast(start, -Vector3.UnitY, 5, out _));
        world.RemoveStatic(old);
        StaticHandle replacement = world.AddStatic(box, Pose.Identity);
        Assert.NotEqual(old, replacement);
        Assert.True(view.Raycast(start, -Vector3.UnitY, 5, out RayHit hit));
        Assert.Equal(replacement, hit.Body);
        view.Dispose();
        Assert.True(world.Raycast(start, -Vector3.UnitY, 5, out _));

        using IPhysicsWorldQueryView active = ((IPhysicsWorld)world).CreateQueryViewExcludingStatics([]);
        world.Dispose();
        Assert.Same(world, active.SourceWorld);
        Assert.Throws<ObjectDisposedException>(() => active.Raycast(start, -Vector3.UnitY, 5, out _));
    }
}
