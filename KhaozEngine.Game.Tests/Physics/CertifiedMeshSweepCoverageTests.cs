using System;
using System.Numerics;
using KhaozEngine.Physics;
using Xunit;
using static KhaozEngine.Tests.Physics.CertifiedGeneralSweepFixture;

namespace KhaozEngine.Tests.Physics;

[Collection("AllocSensitive")]
public sealed class CertifiedMeshSweepCoverageTests
{
    [Trait("Category", "PhysicsParity")]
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

    [Fact]
    [Trait("Category", "PhysicsParity")]
    public void MeshExactly4096RelevantTrianglesComplete()
    {
        using var world = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        world.AddStatic(RepeatedTriangles(4096), Pose.Identity);
        HitContains(Read(world, new(-0.5f, 0.75f, -0.25f), Vector3.Zero), 0, 0);
    }

    static TriangleMeshShape RepeatedTriangles(int count)
    {
        var vertices = new Vector3[count * 3]; var indices = new int[count * 3];
        for (int i = 0; i < count; i++)
        {
            vertices[i * 3] = new(-2, 0, -2); vertices[i * 3 + 1] = new(2, 0, -2); vertices[i * 3 + 2] = new(-2, 0, 2);
            for (int j = 0; j < 3; j++) indices[i * 3 + j] = i * 3 + j;
        }
        return new(vertices, indices);
    }
}
