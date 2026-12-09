using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using Xunit;
using static KhaozEngine.Tests.Physics.CertifiedGeneralSweepFixture;

namespace KhaozEngine.Tests.Physics;

[Collection("AllocSensitive")]
public sealed class CertifiedMeshSweepCoverageTests
{
    [Trait("Category", "NativePhysics")]
    [Fact]
    public void SelectedMeshRetainsTheExactFirstTriangleEvent()
    {
        var mesh = CertifiedMeshSweepTests.Quad();
        var start = new Vector3(-0.5f, 2, -0.25f);
        var delta = new Vector3(0, -4, 0);
        var expected = CertifiedSweepExactOracle.TriangleEntry(mesh.Vertices[mesh.Indices[0]],
            mesh.Vertices[mesh.Indices[1]], mesh.Vertices[mesh.Indices[2]], Pose.Identity, start, 0.25f, 0.5f, delta);
        Assert.InRange(1.25, expected.Lower, expected.Upper);

        using var world = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        StaticHandle far = world.AddStatic(mesh, Pose.At(new(100, 0, 0)));
        Clear(Read(world, start, delta), 4);
        world.AddStatic(mesh, Pose.Identity);
        HitContains(Read(world, start, delta, exclusions: [far]), 1.25, 1.25);
    }

    [Fact]
    public void MeshScaledRotatedBoundsCoverEveryRequiredTriangle()
    {
        var scale = new Vector3(2, 0.5f, 1.5f);
        foreach (Quaternion rotation in new[] { new Quaternion(0.5f, 0.5f, 0.5f, 0.5f), new Quaternion(0, 0, 0.5f, 0.8660254f) })
        {
            using var world = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
            var source = CertifiedMeshSweepTests.Quad();
            var mesh = new TriangleMeshShape(Array.ConvertAll(source.Vertices, vertex => vertex * scale), source.Indices);
            var pose = new Pose(new(3, 2, -4), rotation);
            world.AddStatic(mesh, pose);
            Vector3 start = pose.Position + Vector3.Transform(new Vector3(-0.5f, 0, -1.5f), rotation) + new Vector3(0, 0, -2);
            Vector3 delta = new(0, 0, 4);
            if (rotation.W != 0.5f)
            {
                start = pose.Position + Vector3.Transform(new Vector3(-1, 2, -0.5f), rotation);
                delta = new(2, 0, 0);
            }
            var expected = CertifiedSweepExactOracle.TriangleEntry(mesh.Vertices[mesh.Indices[0]],
                mesh.Vertices[mesh.Indices[1]], mesh.Vertices[mesh.Indices[2]], pose, start, 0.25f, 0.5f, delta);
            HitContains(Read(world, start, delta), expected.Lower, expected.Upper);
        }

        using var closed = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        var closedPose = new Pose(new(3, 2, -4), new(0.5f, 0.5f, 0.5f, 0.5f));
        Vector3 a = new(0, -1, -3), b = new(0, -1, 3), c = new(0, 2, 0);
        closed.AddStatic(new TriangleMeshShape([a, b, c], [0, 1, 2]), closedPose);
        Vector3 centre = new(-0.25f, 4, -5), motion = new(0, -4, 0);
        var entry = CertifiedSweepExactOracle.TriangleEntry(a, b, c, closedPose, centre, 0.25f, 0.5f, motion);
        Assert.Equal((1.5, 1.5), entry);
        HitContains(Read(closed, centre, motion), 1.5, 1.5);
    }

    [Theory]
    [InlineData(4096)]
    [InlineData(4097)]
    [Trait("Category", "NativePhysics")]
    public void MeshDescendantBoundaryRequiresTheCompleteInstalledRoster(int triangleCount)
    {
        var mesh = DistinctMesh(triangleCount);
        var dimensions = new CapsuleQueryDimensions(4, 1);
        var pose = Pose.At(new Vector3(GridMinimum + GridCell * 0.25f, 4.5f, GridMinimum + GridCell * 0.125f));
        using (var first = (JoltPhysicsWorld)PhysicsBackendWorlds.CreateDefault(Vector3.Zero))
        {
            first.AddStatic(new TriangleMeshShape(mesh.Vertices[..3], [0, 1, 2]), Pose.Identity);
            HitContains(first.SweepCapsuleCertified(dimensions, pose, Vector3.Zero), 0, 0);
        }

        using var world = (JoltPhysicsWorld)PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        StaticHandle owner = world.AddStatic(mesh, Pose.Identity);
        using var read = world.AcquireQueryReadLease();
        AssertLosslessRoster(world, read, owner, mesh);
        var result = world.SweepWithBudgetForTests(null, dimensions, pose, Vector3.Zero,
            QueryFilter.StaticsOnly, 4096, out var work);
        Assert.Equal(4096, work.Descendants);
        Assert.Equal(triangleCount == 4097, work.Exhausted);
        SameBits(result, world.SweepCapsuleCertified(dimensions, pose, Vector3.Zero, QueryFilter.StaticsOnly));
        if (triangleCount == 4096) HitContains(result, 0, 0);
        else Refused(result);
        read.AssertCurrent();
    }

    [Fact]
    [Trait("Category", "NativePhysics")]
    public void MeshLaterBackFaceRefusalCannotPublishAnEarlierHit()
    {
        var dimensions = new CapsuleQueryDimensions(0.25f, 1);
        var pose = Pose.At(new Vector3(0, 0.75f, 0));
        using (var first = (JoltPhysicsWorld)PhysicsBackendWorlds.CreateDefault(Vector3.Zero))
        {
            first.AddStatic(new TriangleMeshShape(OpposedTriangles().Vertices, [0, 1, 2]), Pose.Identity);
            HitContains(first.SweepCapsuleCertified(dimensions, pose, Vector3.Zero), 0, 0);
        }

        using var world = (JoltPhysicsWorld)PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        var mesh = OpposedTriangles();
        StaticHandle owner = world.AddStatic(mesh, Pose.Identity);
        using var read = world.AcquireQueryReadLease();
        AssertLosslessRoster(world, read, owner, mesh);

        var result = world.SweepWithBudgetForTests(null, dimensions, pose, Vector3.Zero,
            QueryFilter.StaticsOnly, 4096, out var work);
        Assert.Equal(2, work.Descendants);
        Assert.False(work.Exhausted);
        Refused(result);
        Refused(world.SweepCapsuleCertified(dimensions, pose, Vector3.Zero, QueryFilter.StaticsOnly));
        read.AssertCurrent();
    }

    const float GridMinimum = -1;
    const float GridCell = 1f / 64;

    static TriangleMeshShape DistinctMesh(int count)
    {
        // The extreme vertices set the 21-bit codec steps to exact powers of two.
        float maximum = GridMinimum + MathF.ScaleB((1 << 21) - 1, -20);
        var vertices = new Vector3[count * 3];
        var indices = new int[vertices.Length];
        for (int i = 0; i < count; i++)
        {
            int column = i % 64, row = i / 64;
            float x = GridMinimum + GridCell * column;
            float z = GridMinimum + GridCell * row;
            int first = i * 3;
            vertices[first] = new(x, 0, z);
            vertices[first + 1] = new(column == 63 ? maximum : x + GridCell * 0.5f, 0, z);
            vertices[first + 2] = new(x, 0, i == count - 1 ? maximum : z + GridCell * 0.5f);
            indices[first] = first;
            indices[first + 1] = first + 1;
            indices[first + 2] = first + 2;
        }
        return new(vertices, indices);
    }

    static TriangleMeshShape OpposedTriangles()
    {
        const float minimum = -0.5f;
        float maximum = minimum + MathF.ScaleB((1 << 21) - 1, -20);
        return new([new(minimum, 0, minimum), new(maximum, 0, minimum),
            new(minimum, 0, maximum), new(0, 0, maximum)], [0, 1, 2, 0, 3, 1]);
    }

    static void AssertLosslessRoster(JoltPhysicsWorld world, IPhysicsQueryLease read, StaticHandle owner, TriangleMeshShape mesh)
    {
        var represented = world.ReadRepresentedMeshCountForTests(read, owner);
        Assert.NotNull(represented);
        int count = mesh.Indices.Length / 3;
        Assert.Equal(count, represented.Value.TriangleCount);
        var triangles = world.CopyShapeTriangles(represented.Value.ShapeToken);
        Assert.Equal(count, triangles.Length);
        var ids = new HashSet<uint>();
        foreach (var triangle in triangles)
        {
            Assert.InRange(triangle.feature_id, 0u, (uint)(count - 1));
            Assert.True(ids.Add(triangle.feature_id));
            int first = checked((int)triangle.feature_id * 3);
            Vector3 a = mesh.Vertices[mesh.Indices[first]];
            Vector3 b = mesh.Vertices[mesh.Indices[first + 1]];
            Vector3 c = mesh.Vertices[mesh.Indices[first + 2]];
            Vector3[] stored = [new(triangle.a.x, triangle.a.y, triangle.a.z),
                new(triangle.b.x, triangle.b.y, triangle.b.z), new(triangle.c.x, triangle.c.y, triangle.c.z)];
            Assert.Contains(a, stored);
            Assert.Contains(b, stored);
            Assert.Contains(c, stored);
        }
    }
}
