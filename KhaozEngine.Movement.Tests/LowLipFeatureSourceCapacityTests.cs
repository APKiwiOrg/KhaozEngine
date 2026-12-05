using System;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Bepu;
using KhaozEngine.Physics.Jolt;
using KhaozEngine.Tests.Physics;
using Xunit;
using static KhaozEngine.Tests.Movement.CornerFeatureOracle;

namespace KhaozEngine.Tests.Movement;

public class LowLipFeatureSourceCapacityTests
{
    [Theory, MemberData(nameof(PhysicsBackendWorlds.Backends), MemberType = typeof(PhysicsBackendWorlds))]
    [Trait("Category", "PhysicsParity")]
    public void ActualSixtyFiveThousandFiveHundredThirtySeventhSourceTriangleRefusesAtomically(bool useJolt)
    {
        // One fixed functional fixture at the first refused source count, not a throughput or stress test.
        // Every triangle is an upward right triangle in its own 1/8 m cell, with side 1/16 m.
        // Distinct cells have disjoint closed triangle bounds separated by at least 1/16 m.
        const int triangleCount = 65537, columns = 257;
        const float spacing = 1f / 8, side = 1f / 16;
        var vertices = new Vector3[triangleCount * 3];
        var indices = new int[vertices.Length];
        for (int i = 0; i < triangleCount; i++)
        {
            // All integer products and sums below are exactly representable binary32 dyadics.
            float x = (i % columns) * spacing, z = (i / columns) * spacing;
            int first = i * 3;
            vertices[first] = new(x, 0, z);
            vertices[first + 1] = new(x + side, 0, z);
            vertices[first + 2] = new(x, 0, z + side);
            indices[first] = first;
            indices[first + 1] = first + 1;
            indices[first + 2] = first + 2;
        }
        Assert.True(spacing > side && side > 0);
        Assert.InRange((columns - 1) * spacing + side, 0f, 64f);
        Assert.InRange(((triangleCount - 1) / columns) * spacing + side, 0f, 64f);
        Assert.Equal(new R(1, 256), R.From(side) * R.From(side));

        int last = (triangleCount - 1) * 3;
        if (useJolt)
        {
            // A dyadic decoder scale preserves the cell grid and its final triangle.
            float extent = MathF.ScaleB((1 << 21) - 1, -15);
            vertices[last] = new(extent - side, 0, extent - side);
            vertices[last + 1] = new(extent, 0, extent - side);
            vertices[last + 2] = new(extent - side, 0, extent);
        }
        var shape = new TriangleMeshShape(vertices, indices);
        using var world = PhysicsBackendWorlds.Create(useJolt, Vector3.Zero);
        StaticHandle installed = world.AddStatic(shape, Pose.Identity);
        using IPhysicsWorldQueryView view = world.CreateQueryViewExcludingStatics([]);
        var features = Assert.IsAssignableFrom<IPhysicsCapsuleFeatures>(view);
        using IPhysicsQueryLease lease = Assert.IsAssignableFrom<IPhysicsQueryLeaseSource>(view).AcquireQueryReadLease();
        lease.AssertCurrent();
        Assert.Same(world, lease.SourceWorld);
        Assert.Same(world, view.SourceWorld);
        Assert.Equal(Vector3.Zero, lease.Origin);
        Assert.Equal(Vector3.Zero, view.Origin);

        JoltRepresentedMeshCount? representedBefore = null;
        if (world is BepuPhysicsWorld bepu)
            AssertInstalledCapacityMesh(bepu, shape, triangleCount);
        if (world is JoltPhysicsWorld jolt)
        {
            representedBefore = jolt.ReadRepresentedMeshCountForTests(lease, installed, (JoltQueryView)view);
            Assert.NotNull(representedBefore);
            Assert.NotEqual(0UL, representedBefore.Value.ShapeToken);
            Assert.Equal(triangleCount, representedBefore.Value.TriangleCount);
        }

        Vector3 interior = new(side / 4, 0, side / 4);
        Assert.True(R.From(interior.X) > R.Zero && R.From(interior.Z) > R.Zero);
        Assert.True(R.From(interior.X) + R.From(interior.Z) < R.From(side));
        AssertInstalledTriangleFront(view, installed, interior);
        AssertInstalledTriangleFront(view, installed, vertices[last] + interior);
        Assert.Equal(triangleCount, shape.Indices.Length / 3);
        var capsule = new CapsuleShape(0.25f, 0.5f);
        Pose candidate = Pose.At(interior + Vector3.UnitY * 0.5f);
        ExactVector delta = AxisLower(capsule, candidate) - Point(interior);
        Assert.Equal(R.From(capsule.Radius) * R.From(capsule.Radius), delta.LengthSquared());

        CapsuleIncidentFace[] faces = Sentinels(), original = (CapsuleIncidentFace[])faces.Clone();
        // Exactly one feature query. Capture must refuse the actual source count before enumerating geometry.
        CapsuleFeatureResult result = features.QueryCapsuleFeature(lease, installed, capsule, candidate,
            0, faces, QueryFilter.StaticsOnly);
        AssertRefused(result, faces, original, CapsuleFeatureStatus.CapacityExceeded);
        if (world is BepuPhysicsWorld afterQuery)
            AssertInstalledCapacityMesh(afterQuery, shape, triangleCount);
        if (world is JoltPhysicsWorld afterJolt)
        {
            var representedAfter = afterJolt.ReadRepresentedMeshCountForTests(lease, installed, (JoltQueryView)view);
            Assert.NotNull(representedAfter);
            Assert.Equal(representedBefore!.Value.ShapeToken, representedAfter.Value.ShapeToken);
            Assert.Equal(triangleCount, representedAfter.Value.TriangleCount);
        }
        lease.AssertCurrent();
    }
}
