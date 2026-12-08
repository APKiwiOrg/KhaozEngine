using System;
using System.Numerics;
using KhaozEngine.Physics;
using Xunit;
using static KhaozEngine.Tests.Physics.CertifiedGeneralSweepFixture;

namespace KhaozEngine.Tests.Physics;

[Collection("AllocSensitive")]
public sealed class CertifiedMeshSweepLifetimeTests
{
    [Fact]
    [Trait("Category", "PhysicsParity")]
    public void RotatedScaledMeshWarmSweepOverloadsAllocateNothing()
    {
        var source = CertifiedMeshSweepTests.Quad();
        var scale = new Vector3(2, 0.5f, 1.5f);
        var mesh = new TriangleMeshShape(Array.ConvertAll(source.Vertices, point => point * scale), source.Indices);
        var pose = new Pose(new(3, 2, -4), new(0, 0, 0.5f, 0.8660254f));
        Vector3 start = pose.Position + Vector3.Transform(new Vector3(-1, 2, -0.5f), pose.Orientation);
        Vector3 motion = new(2, 0, 0);
        var shape = new CapsuleShape(0.25f, 1);
        var bracket = CertifiedSweepExactOracle.TriangleEntry(mesh.Vertices[mesh.Indices[0]],
            mesh.Vertices[mesh.Indices[1]], mesh.Vertices[mesh.Indices[2]], pose, start, shape.Radius, shape.Length * 0.5f, motion);

        using var world = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        world.AddStatic(mesh, pose);
        var expected = Read(world, start, motion, shape.Radius, shape.Length);
        HitContains(expected, bracket.Lower, bracket.Upper);
        CertifiedSweepAllocationTests.AssertWarmSweepOverloads(world, shape, Pose.At(start), motion, expected);
    }

    [Fact]
    [Trait("Category", "PhysicsParity")]
    public void ReplacedMeshRetainsWarmOverloadParityClosedTangencyAndAtomicRefusal()
    {
        using var world = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        StaticHandle original = world.AddStatic(CertifiedMeshSweepTests.Quad(), Pose.Identity);
        Vector3 start = new(-0.5f, 2, -0.25f), motion = new(0, -4, 0);
        HitContains(Read(world, start, motion), 1.25, 1.25);

        world.Rebase(new(16, 8, -16));
        Vector3 localStart = start - world.Origin;
        HitContains(Read(world, localStart, motion), 1.25, 1.25);
        world.RemoveStatic(original);
        Clear(Read(world, localStart, motion), 4);
        var larger = new TriangleMeshShape(
            [new(-3, 0, -3), new(3, 0, -3), new(-3, 0, 3), new(3, 0, 3)], [0, 1, 2, 1, 3, 2]);
        StaticHandle replacement = world.AddStatic(larger, Pose.At(-world.Origin));
        Assert.NotEqual(original, replacement);
        HitContains(Read(world, localStart, motion), 1.25, 1.25);
        Clear(Read(world, localStart, motion, exclusions: [replacement]), 4);

        var tangent = new CapsuleShape(0.25f, 0);
        Vector3 tangentStart = new Vector3(0, 0.25f, 0) - world.Origin;
        var contact = Read(world, tangentStart, Vector3.Zero, tangent.Radius, tangent.Length);
        HitContains(contact, 0, 0);
        CertifiedSweepAllocationTests.AssertWarmSweepOverloads(world, tangent, Pose.At(tangentStart), Vector3.Zero, contact);

        QueryFilter unsupported = QueryFilter.All with { Layers = 1 };
        foreach ((float radius, float length) in new[] { (0.4f, 0.59999996f), (0.40000007f, 0.6000001f), (0.25f, 0f) })
        {
            var shape = new CapsuleShape(radius, length);
            var result = Read(world, localStart, motion, radius, length);
            double entry = 2d - radius - length * 0.5d;
            HitContains(result, entry, entry);
            CertifiedSweepAllocationTests.AssertWarmSweepOverloads(world, shape, Pose.At(localStart), motion, result);
            CertifiedSweepAllocationTests.AssertWarmSweepOverloads(world, shape, Pose.At(localStart), motion, default, unsupported);
        }
    }
}
