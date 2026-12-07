using System;
using System.Numerics;
using KhaozEngine.Physics;
using Xunit;

namespace KhaozEngine.Tests.Physics;

public sealed class PhysicsWorldDeterminismTests
{
    [Theory, MemberData(nameof(PhysicsBackendWorlds.Backends), MemberType = typeof(PhysicsBackendWorlds))]
    [Trait("Category", "PhysicsParity")]
    public void HeadlessStepRepeatsRayAndSweepBitExactly(bool candidate)
    {
        var first = RunOnce(candidate);
        var repeated = RunOnce(candidate);
        Assert.Equal(first, repeated);
    }

    static (int RayDistance, int SweepDistance) RunOnce(bool candidate)
    {
        using var world = PhysicsBackendWorlds.Create(candidate, Vector3.Zero);
        StaticHandle box = world.AddStatic(new BoxShape(Vector3.One), Pose.At(new(0, 0, 5)));
        world.Step(1f / 60f);

        Assert.True(world.Raycast(Vector3.Zero, Vector3.UnitZ, 100, out RayHit ray));
        Assert.Equal(box, ray.Body);
        Assert.Equal(4, ray.Distance);
        Assert.True(world.SweepCapsule(new CapsuleShape(0.4f, 1), Pose.Identity, Vector3.UnitZ, 100, out SweepHit sweep));
        Assert.Equal(box, sweep.Body);
        float entry = 4 - 0.4f;
        Assert.InRange(sweep.Distance, entry - 0.005f, entry + 0.005f);
        return (BitConverter.SingleToInt32Bits(ray.Distance), BitConverter.SingleToInt32Bits(sweep.Distance));
    }
}
