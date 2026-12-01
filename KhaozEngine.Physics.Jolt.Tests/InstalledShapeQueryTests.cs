using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.Native.Interop;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Physics.Jolt;

public sealed class InstalledShapeQueryTests
{
    private static Pose At(float y) => new(new Vector3(0, y, 0), Quaternion.Identity);

    [NativeFact]
    public void EqualDistanceHitsOrderByStableIdAndTieBreak()
    {
        using IPhysicsWorld world = JoltPhysicsWorld.Create(JoltWorldOptions.Default with { BodyCapacity = 3 });
        var box = new BoxShape(Vector3.One);
        StaticHandle retired = world.AddStatic(box, Pose.Identity);
        StaticHandle right = world.AddStatic(box, Pose.At(new Vector3(0.5f, 0, 0)));
        StaticHandle left = world.AddStatic(box, Pose.At(new Vector3(-0.5f, 0, 0)));
        world.RemoveStatic(retired);
        StaticHandle middle = world.AddStatic(box, Pose.Identity);
        StaticHandle[] expected = new[] { middle, left, right }.OrderBy(handle => handle.Value).ToArray();
        var actual = new StaticHandle[expected.Length];
        Vector3 origin = 3 * Vector3.UnitY;

        for (int i = 0; i < actual.Length; i++)
        {
            using IPhysicsWorldQueryView view = world.CreateQueryViewExcludingStatics(actual.AsSpan(0, i));
            Assert.True(view.Raycast(origin, -Vector3.UnitY, 4, out RayHit hit, QueryFilter.StaticsOnly));
            Assert.Equal(2f, hit.Distance);
            actual[i] = Assert.IsType<StaticHandle>(hit.Body);
        }

        Assert.Equal(expected, actual);
    }

    [NativeTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void DegenerateHullRefusesBeforeInstallation(bool paddedFace)
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        var vertices = new Vector3[paddedFace ? 261 : 257];
        if (paddedFace)
        {
            Array.Fill(vertices, new Vector3(-1, -1, -1));
            for (int corner = 0; corner < 4; corner++)
                vertices[257 + corner] = new((corner & 1) == 0 ? -1 : 1, -1, (corner & 2) == 0 ? -1 : 1);
        }
        else
            for (int i = 0; i < vertices.Length; i++)
                vertices[i] = new Vector3(i, 0, 0);
        long generation = world.StaticGeometryGeneration;

        var refused = Assert.Throws<PhysicsWorldException>(
            () => world.AddStatic(new ConvexHullShape(vertices), Pose.Identity));

        Assert.Equal(PhysicsWorldFailureReason.ShapeGeometryAuditFailed, refused.Reason);
        Assert.Equal(1ul, refused.LogicalId);
        Assert.Equal(generation, world.StaticGeometryGeneration);
        Assert.Empty(world.CopyLiveLeafBounds());
    }

    [NativeTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReducedHullWithInteriorPaddingKeepsStockFaces(bool distinctInterior)
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        var vertices = new Vector3[257];
        for (int corner = 0; corner < 8; corner++)
            vertices[corner] = new((corner & 1) == 0 ? -1 : 1, (corner & 2) == 0 ? -1 : 1,
                (corner & 4) == 0 ? -1 : 1);
        vertices[8] = new(0, MathF.BitIncrement(1f), 0);
        if (distinctInterior)
            for (int i = 9; i < vertices.Length; i++)
                vertices[i] = new(i / 512f, 0, 0);

        StaticHandle installed = world.AddStatic(new ConvexHullShape(vertices), Pose.Identity);

        var leaf = Assert.Single(world.CopyLiveLeafBounds());
        Assert.Equal((ulong)installed.Value, leaf.logical_id);
        var faces = world.CopyShapeFaces(leaf.shape);
        Assert.Equal(6, faces.Length);
        Assert.All(faces, face => Assert.Equal(4u, face.vertex_count));
    }

    [NativeFact]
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

    [NativeFact]
    public unsafe void DecodedMeshDriftHasADistinctRefusalAndKeepsTheSceneGeneration()
    {
        using NativeWorldHandle world = NativeWorldHandle.Create(new khaoz_world_desc
        {
            byte_size = (uint)sizeof(khaoz_world_desc),
            abi_version = KhaozNative.KHAOZ_NATIVE_ABI_VERSION,
            body_capacity = 16,
            pair_capacity = 64,
            contact_capacity = 64,
            scratch_capacity = 1024 * 1024,
            worker_mode = (uint)khaoz_worker_mode.KHAOZ_WORKER_SINGLE,
        });
        const ulong existingId = 17;
        const ulong refusedId = 93;
        khaoz_installed_shape existing = Install(new BoxShape(Vector3.One), existingId);
        ulong generation = ReadSingleLeaf(existing.generation).generation;
        var mesh = new TriangleMeshShape(
            [Vector3.Zero, new Vector3(16384, 0, 0), new Vector3(0.00390625f, 0, 4)], [0, 1, 2]);

        var failure = Assert.Throws<PhysicsWorldException>(() => Install(mesh, refusedId));
        Assert.Equal(PhysicsWorldFailureReason.ShapeGeometryAuditFailed, failure.Reason);
        Assert.Equal(0u, failure.OperationIndex);
        Assert.Equal(refusedId, failure.LogicalId);
        khaoz_leaf_bounds unchanged = ReadSingleLeaf(generation);
        Assert.Equal(existingId, unchanged.logical_id);
        Assert.Equal(generation, unchanged.generation);

        khaoz_installed_shape Install(PhysicsShape shape, ulong logicalId)
        {
            var body = new khaoz_body_install
            {
                logical_id = logicalId,
                pose = PhysicsBatch.Pose(Pose.Identity),
                mobility = (uint)khaoz_mobility.KHAOZ_MOBILITY_STATIC,
                layer_mask = 1,
                friction = PhysicsMaterial.Default.Friction,
            };
            khaoz_installed_shape result = default;
            khaoz_operation_error error = default;
            PhysicsBatch.Check(new JoltShapeInput(shape).Install(world, &body, &result, &error), error);
            return result;
        }

        khaoz_leaf_bounds ReadSingleLeaf(ulong expectedGeneration)
        {
            khaoz_leaf_bounds leaf = default;
            khaoz_counts counts = default;
            PhysicsBatch.Check(world.Read(expectedGeneration,
                (khaoz_record_kind)khaoz_leaf_record_kind.KHAOZ_RECORD_LIVE_LEAF_BOUNDS, &leaf, 1, &counts));
            Assert.Equal(1u, counts.written);
            return leaf;
        }
    }

    [NativeFact]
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

    [NativeFact]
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
