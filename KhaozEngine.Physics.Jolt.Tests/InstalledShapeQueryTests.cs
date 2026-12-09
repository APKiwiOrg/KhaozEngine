using System;
using System.Collections.Generic;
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

    [Fact, Trait("Category", "Native")]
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

    [Theory, Trait("Category", "Native")]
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

    [Theory, Trait("Category", "Native")]
    [InlineData(false)]
    [InlineData(true)]
    public void ReducedHullWithInteriorPaddingKeepsTheAuthoredSurface(bool distinctInterior)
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

        Assert.True(world.Raycast(2 * Vector3.UnitY, -Vector3.UnitY, 2, out RayHit hit, QueryFilter.StaticsOnly));
        Assert.Equal(installed, hit.Body);
        Assert.InRange(hit.Point.Y, vertices[8].Y - 0.001f, vertices[8].Y + 0.001f);
    }

    [Fact, Trait("Category", "Native")]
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

    [Fact, Trait("Category", "Native")]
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

    [Fact, Trait("Category", "Native")]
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

    [Theory, Trait("Category", "Native")]
    [InlineData(false)]
    [InlineData(true)]
    public void RemovingOwnedShapeRetiresItsNativeEvidenceAcrossReinstall(bool mesh)
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default with { BodyCapacity = 1 });
        var meshShape = new TriangleMeshShape([new(-2, 0, -2), new(0, 0, 2), new(2, 0, -2)], [0, 2, 1]);
        var box = new CompoundChild(new BoxShape(Vector3.One), Pose.At(new(0, -1, 0)));
        var sphere = new SphereShape(0.5f);
        PhysicsShape firstShape = mesh ? meshShape : new CompoundShape([box, new(sphere, Pose.At(new(-4, 0, 0)))]);
        PhysicsShape replacementShape = mesh ? meshShape : new CompoundShape([box, new(sphere, Pose.At(new(4, 0, 0)))]);
        using var writer = world.AcquireStaticMutationLease();
        Vector3 ray = new(0, 3, 0);
        var first = world.AddStatic(firstShape, Pose.Identity);
        using var excluded = world.CreateQueryViewExcludingStatics([first]);
        Assert.False(excluded.Raycast(ray, -Vector3.UnitY, 5, out _));
        ulong oldToken = AssertLeafRoster(first, -4);
        Assert.NotEmpty(world.CopyShapeManifest(oldToken));
        Assert.True(world.Raycast(ray, -Vector3.UnitY, 5, out RayHit hit));
        Assert.Equal(first, hit.Body);

        world.RemoveStatic(first);
        Assert.Empty(world.CopyLiveLeafBounds());
        Assert.Equal(PhysicsWorldFailureReason.StaleHandle,
            Assert.Throws<PhysicsWorldException>(() => world.CopyShapeManifest(oldToken)).Reason);
        Assert.False(world.Raycast(ray, -Vector3.UnitY, 5, out _));

        var replacement = world.AddStatic(replacementShape, Pose.Identity);
        Assert.NotEqual(first, replacement);
        Assert.NotEqual(oldToken, AssertLeafRoster(replacement, 4));
        Assert.Equal(PhysicsWorldFailureReason.StaleHandle,
            Assert.Throws<PhysicsWorldException>(() => world.CopyShapeManifest(oldToken)).Reason);
        Assert.True(world.Raycast(ray, -Vector3.UnitY, 5, out hit));
        Assert.Equal(replacement, hit.Body);
        Assert.Equal(3, hit.Distance);
        Assert.True(excluded.Raycast(ray, -Vector3.UnitY, 5, out var throughOldView));
        Assert.Equal(replacement, throughOldView.Body);
        writer.AssertCurrent();

        ulong AssertLeafRoster(StaticHandle owner, float sphereX)
        {
            var bounds = world.CopyLiveLeafBounds();
            uint[] ids = mesh ? [0] : [0, 1];
            Assert.Equal(ids, bounds.Select(bound => bound.leaf_id).Order());
            ulong token = bounds[0].shape;
            Assert.All(bounds, bound =>
            {
                Assert.Equal((ulong)owner.Value, bound.logical_id);
                Assert.Equal(token, bound.shape);
            });

            (uint, khaoz_shape_kind, Vector3)[] expected = mesh
                ? [(0, khaoz_shape_kind.KHAOZ_SHAPE_MESH, Vector3.Zero)]
                : [(0, khaoz_shape_kind.KHAOZ_SHAPE_BOX, new(0, -1, 0)),
                    (1, khaoz_shape_kind.KHAOZ_SHAPE_SPHERE, new(sphereX, 0, 0))];
            var roster = world.CopyShapeLeaves(token).OrderBy(leaf => leaf.leaf_id).Select(leaf =>
                (leaf.leaf_id, (khaoz_shape_kind)leaf.kind,
                    new Vector3(leaf.pose.position.x, leaf.pose.position.y, leaf.pose.position.z)));
            Assert.Equal(expected, roster);
            return token;
        }
    }

    [Fact, Trait("Category", "Native")]
    public void InstalledMeshManifestRetainsTriangleCountBeyondFeatureQueryCapacity()
    {
        const int triangles = 65537, columns = 257;
        var vertices = new Vector3[triangles * 3];
        var indices = new int[vertices.Length];
        for (int i = 0; i < triangles; i++)
        {
            var corner = new Vector3(i % columns * 0.125f, 0, i / columns * 0.125f);
            vertices[3 * i] = corner;
            vertices[3 * i + 1] = corner + new Vector3(0.0625f, 0, 0);
            vertices[3 * i + 2] = corner + new Vector3(0, 0, 0.0625f);
            indices[3 * i] = 3 * i;
            indices[3 * i + 1] = 3 * i + 1;
            indices[3 * i + 2] = 3 * i + 2;
        }

        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        StaticHandle installed = world.AddStatic(new TriangleMeshShape(vertices, indices), Pose.Identity);
        using var read = world.AcquireQueryReadLease();
        var bound = Assert.Single(world.CopyLiveLeafBounds());
        Assert.Equal((ulong)installed.Value, bound.logical_id);
        var manifest = Assert.Single(world.CopyShapeManifest(bound.shape));
        Assert.Equal((uint)khaoz_shape_kind.KHAOZ_SHAPE_MESH, manifest.kind);
        Assert.Equal((uint)triangles, manifest.feature_count);
        read.AssertCurrent();
    }

    [Fact, Trait("Category", "Native")]
    public void RecycledStaticIsVisibleThroughAnOldExclusion()
    {
        using JoltPhysicsWorld world = JoltPhysicsWorld.Create(JoltWorldOptions.Default with { BodyCapacity = 1 });
        var box = new BoxShape(Vector3.One);
        StaticHandle old = world.AddStatic(box, Pose.Identity);
        using IPhysicsWorldQueryView view = ((IPhysicsWorld)world).CreateQueryViewExcludingStatics([old]);
        Vector3 start = 3 * Vector3.UnitY;
        Assert.False(view.Raycast(start, -Vector3.UnitY, 5, out _));
        AssertCapture(null, Vector3.Zero);
        world.RemoveStatic(old);
        AssertCapture(null, Vector3.Zero);
        StaticHandle replacement = world.AddStatic(box, Pose.Identity);
        Assert.NotEqual(old, replacement);
        Assert.True(view.Raycast(start, -Vector3.UnitY, 5, out RayHit hit));
        Assert.Equal(replacement, hit.Body);
        AssertCapture(replacement, Vector3.Zero);
        Vector3 origin = new(0, 0.5f, 0);
        world.Rebase(origin);
        AssertCapture(replacement, origin);
        view.Dispose();
        Assert.True(world.Raycast(start - origin, -Vector3.UnitY, 5, out _));

        using IPhysicsWorldQueryView active = ((IPhysicsWorld)world).CreateQueryViewExcludingStatics([]);
        world.Dispose();
        Assert.Same(world, active.SourceWorld);
        Assert.Throws<ObjectDisposedException>(() => active.Raycast(start, -Vector3.UnitY, 5, out _));

        void AssertCapture(StaticHandle? expectedOwner, Vector3 expectedOrigin)
        {
            using var lease = ((IPhysicsQueryLeaseSource)view).AcquireQueryReadLease();
            Assert.Equal(expectedOrigin, lease.Origin);
            var evidence = Assert.IsAssignableFrom<IPhysicsStaticEvidence>(view);
            var corners = new HashSet<PhysicsEvidencePoint>();
            int faces = 0;
            Assert.Equal(PhysicsEvidenceStatus.Complete,
                evidence.CaptureStaticEvidence(lease, new(-2), new(2), 8, Visit));
            Assert.Equal(expectedOwner.HasValue ? 6 : 0, faces);
            if (expectedOwner.HasValue)
            {
                PhysicsEvidencePoint[] expected =
                [
                    new(-1, -1 - expectedOrigin.Y, -1), new(-1, -1 - expectedOrigin.Y, 1),
                    new(1, -1 - expectedOrigin.Y, -1), new(1, -1 - expectedOrigin.Y, 1),
                    new(-1, 1 - expectedOrigin.Y, -1), new(-1, 1 - expectedOrigin.Y, 1),
                    new(1, 1 - expectedOrigin.Y, -1), new(1, 1 - expectedOrigin.Y, 1),
                ];
                Assert.Equal(expected, corners.OrderBy(p => p.Y).ThenBy(p => p.X).ThenBy(p => p.Z));
            }

            bool Visit(in PhysicsEvidenceFace face, ReadOnlySpan<PhysicsEvidencePoint> points)
            {
                Assert.Equal(expectedOwner, face.Static);
                Assert.Equal(0, face.Leaf);
                Assert.Equal(PhysicsEvidenceKind.SolidPolygon, face.Kind);
                Assert.Equal(4, points.Length);
                foreach (var point in points) corners.Add(point);
                faces++;
                return true;
            }
        }
    }
}
