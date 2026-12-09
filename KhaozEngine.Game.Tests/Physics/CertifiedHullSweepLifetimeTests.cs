using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using Xunit;
using static KhaozEngine.Tests.Physics.CertifiedGeneralSweepFixture;

namespace KhaozEngine.Tests.Physics;

[Collection("AllocSensitive")]
public sealed class CertifiedHullSweepLifetimeTests
{
    [Fact]
    public void HullMutationDimensionAndExactFallbackAllocateNothing()
    {
        using var world = (JoltPhysicsWorld)PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        StaticHandle handle = world.AddStatic(CertifiedHullSweepTests.Tetrahedron(), Pose.Identity);
        Vector3 start = new(-2, 0.75f, 0.25f), delta = new(4, 0, 0);
        HitContains(Read(world, start, delta), 1.75, 1.75);
        world.Rebase(new(16, 8, -16));
        HitContains(Read(world, start - world.Origin, delta), 1.75, 1.75);
        world.Rebase(world.Origin);
        world.RemoveStatic(handle);
        Clear(Read(world, start - world.Origin, delta), 4);
        StaticHandle replacement = world.AddStatic(CertifiedHullSweepTests.Tetrahedron(), Pose.At(-world.Origin));
        HitContains(Read(world, start - world.Origin, delta), 1.75, 1.75);
        DynamicBodyHandle body = world.AddDynamic(CertifiedHullSweepTests.Tetrahedron(), Pose.At(new(40, 0, 0)), new DynamicBodyDescription(1));
        StepUntilSleeping(world, body);
        HitContains(Read(world, new(38, 0.75f, 0.25f), delta, filter: QueryFilter.DynamicsOnly), 1.75, 1.75);
        world.SetDynamicVelocity(body, Vector3.UnitX, Vector3.Zero);
        Assert.True(world.IsAwake(body));
        world.Step(1f / 30);
        Pose pose = world.GetDynamicPose(body);
        HitContains(Read(world, pose.Position + start, delta, filter: QueryFilter.DynamicsOnly), 1.75, 1.75);
        world.RemoveDynamic(body);
        foreach ((float radius, float length) in new[] { (0.4f, 0.59999996f), (0.40000007f, 0.6000001f), (0.25f, 0f) })
        {
            var shape = new CapsuleShape(radius, length);
            Vector3 query = start - world.Origin;
            Pose tangent = Pose.At(new Vector3(-radius, 0.5f, 0.5f) - world.Origin);
            var expected = Read(world, query, delta, radius, length);
            HitContains(expected, 2d - radius, 2d - radius);
            var boundary = Read(world, tangent.Position, Vector3.Zero, radius, length, useDimensions: true);
            // The represented frame difference rounds toward the face or remains exact.
            Assert.InRange(Math.Abs((double)tangent.Position.X + world.Origin.X), 0, radius);
            HitContains(boundary, 0, 0);
            CertifiedSweepAllocationTests.AssertWarmSweepOverloads(world, shape, Pose.At(query), delta, expected);
            CertifiedSweepAllocationTests.AssertWarmSweepOverloads(world, shape, tangent, Vector3.Zero, boundary);
        }

        var installed = Assert.Single(world.CopyLiveLeafBounds());
        Assert.Equal((ulong)replacement.Value, installed.logical_id);
        var placement = CertifiedSweepLifetimeTests.InstalledPose(installed.pose);
        Vector3 corner = new(installed.maximum.x, installed.maximum.y, installed.maximum.z);
        Assert.False(world.ReplaceProofPlacementForTests(replacement, 0, placement, new PhysicsAabb(corner, corner)));
        CertifiedSweepAllocationTests.AssertWarmSweepOverloads(world, new CapsuleShape(0.25f, 0),
            Pose.At(start - world.Origin), delta, default);
    }
}
