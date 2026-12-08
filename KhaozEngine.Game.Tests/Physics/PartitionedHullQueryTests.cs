using System;
using System.Numerics;
using KhaozEngine.Physics;
using Xunit;

namespace KhaozEngine.Tests.Physics;

public sealed class PartitionedHullQueryTests
{
    const int Sides = 130;
    const float PrismRadius = 8;
    const float WitnessTolerance = 0.001f;

    [Theory, MemberData(nameof(PhysicsBackendWorlds.Backends), MemberType = typeof(PhysicsBackendWorlds))]
    [Trait("Category", "PhysicsParity"), Trait("Issue", "2050")]
    public void RayHitsTheNarrowOuterSideOfAnOverLimitHull(bool candidate)
    {
        using var world = PhysicsBackendWorlds.Create(candidate);
        StaticHandle owner = InstallPrism(world);
        float faceX = (float)(PrismRadius * Math.Cos(Math.PI / Sides));
        var start = new Vector3(10, 0.25f, 0);
        var expectedPoint = new Vector3(faceX, start.Y, start.Z);

        Assert.True(world.Raycast(start, -Vector3.UnitX, 5, out var hit, QueryFilter.StaticsOnly));
        Assert.Equal(owner, hit.Body);
        Assert.InRange(MathF.Abs(hit.Distance - (start.X - faceX)), 0, WitnessTolerance);
        AssertNear(hit.Point, expectedPoint);
        AssertNear(hit.Normal, Vector3.UnitX);
    }

    [Theory, MemberData(nameof(PhysicsBackendWorlds.Backends), MemberType = typeof(PhysicsBackendWorlds))]
    [Trait("Category", "PhysicsParity"), Trait("Issue", "2050")]
    public void InitialCapsuleContactPushesOutThroughTheNarrowOuterSideOfAnOverLimitHull(bool candidate)
    {
        using var world = PhysicsBackendWorlds.Create(candidate);
        StaticHandle owner = InstallPrism(world);
        var capsule = new CapsuleShape(0.25f, 0.5f);
        float faceX = (float)(PrismRadius * Math.Cos(Math.PI / Sides));
        var center = new Vector3(faceX + 0.1875f, 0.25f, 0);

        Assert.True(world.SweepCapsule(capsule, Pose.At(center), -Vector3.UnitX, 2, out var hit, QueryFilter.StaticsOnly));
        Assert.Equal(owner, hit.Body);
        Assert.Equal(0f, hit.Distance);
        // Bepu's zero-time callback carries only the hit time and collidable.
        if (candidate)
        {
            Assert.InRange(MathF.Abs(hit.Point.X - faceX), 0, WitnessTolerance);
            AssertNear(hit.Normal, Vector3.UnitX);
        }
        Assert.True(world.ComputePenetration(capsule, Pose.At(center), out var translation));
        AssertNear(translation, (faceX - (center.X - capsule.Radius)) * Vector3.UnitX);
    }

    static StaticHandle InstallPrism(IPhysicsWorld world)
    {
        // Two regular 130-gons expose 260 genuine corners, above Jolt's 256-corner limit.
        var corners = new Vector3[2 * Sides];
        for (int side = 0; side < Sides; side++)
        {
            double angle = Math.Tau * (side - 0.5) / Sides;
            var end = new Vector3((float)(PrismRadius * Math.Cos(angle)), -1, (float)(PrismRadius * Math.Sin(angle)));
            corners[2 * side] = end;
            corners[2 * side + 1] = end with { Y = 1 };
        }
        return world.AddStatic(new ConvexHullShape(corners), Pose.Identity);
    }

    static void AssertNear(Vector3 actual, Vector3 expected) =>
        Assert.InRange(Vector3.Distance(actual, expected), 0, WitnessTolerance);
}
