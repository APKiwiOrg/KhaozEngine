using System;
using System.Numerics;
using KhaozEngine.Physics;
using Xunit;

namespace KhaozEngine.Tests.Physics;

internal static partial class CertifiedGeneralSweepFixture
{
    internal static ConvexHullShape OverFaceCapHull()
    {
        // A closed 255-prism has 257 faces, beyond the fixed GS-3 face cap.
        var points = new Vector3[510];
        for (int i = 0; i < 255; i++)
        {
            float angle = i * (2 * MathF.PI / 255);
            float y = 8 * MathF.Cos(angle), z = 8 * MathF.Sin(angle);
            points[i * 2] = new(-1, y, z);
            points[i * 2 + 1] = new(1, y, z);
        }
        return new(points);
    }

    internal static StaticHandle AddOverFaceCapHull(IPhysicsWorld world, Pose pose) =>
        world.AddStatic(OverFaceCapHull(), pose);

    internal static CapsuleSweepResult Read(IPhysicsWorld world, Vector3 centre, Vector3 delta,
        float radius = 0.25f, float length = 1f, QueryFilter filter = default,
        bool useDimensions = false, StaticHandle[]? exclusions = null)
    {
        using IPhysicsWorldQueryView? view = exclusions is null ? null : world.CreateQueryViewExcludingStatics(exclusions);
        object receiver = (object?)view ?? world;
        using IPhysicsQueryLease lease = ((IPhysicsQueryLeaseSource)receiver).AcquireQueryReadLease();
        lease.AssertCurrent();
        Assert.Same(receiver is IPhysicsWorldQueryView selected ? selected.SourceWorld : receiver, lease.SourceWorld);
        CapsuleSweepResult result = useDimensions
            ? ((IPhysicsCapsuleGeometryQueries)receiver).SweepCapsuleCertified(new CapsuleQueryDimensions(radius, length),
                Pose.At(centre), delta, filter)
            : Assert.IsAssignableFrom<IPhysicsCapsuleSweep>(receiver).SweepCapsuleCertified(new CapsuleShape(radius, length),
                Pose.At(centre), delta, filter);
        lease.AssertCurrent();
        return result;
    }

    internal static void Clear(CapsuleSweepResult result, float representedLength)
    {
        Assert.Equal(CapsuleSweepStatus.Clear, result.Status);
        Assert.Equal(representedLength, result.ClearThroughDistance);
        Assert.Null(result.ImpactDistance);
        Assert.InRange(result.CertifiedErrorMetres, 0f, 0.001f);
    }

    internal static void HitContains(CapsuleSweepResult result, double trueLower, double trueUpper)
    {
        Assert.Equal(CapsuleSweepStatus.Hit, result.Status);
        Assert.NotNull(result.ImpactDistance);
        Assert.True(result.ClearThroughDistance <= trueLower);
        Assert.True(trueLower <= trueUpper && trueUpper <= result.ImpactDistance.Value);
        Assert.InRange((double)result.ImpactDistance.Value - result.ClearThroughDistance, 0, result.CertifiedErrorMetres);
        Assert.InRange(result.CertifiedErrorMetres, 0f, 0.001f);
    }

    internal static void StepUntilSleeping(IPhysicsWorld world, DynamicBodyHandle body)
    {
        const float step = 1f / 60f;
        Assert.True(world.IsAwake(body));
        for (int tick = 0; tick < 120 && world.IsAwake(body); tick++)
            world.Step(step);
        Assert.False(world.IsAwake(body));
    }

    internal static void Refused(CapsuleSweepResult result) => Assert.Equal(default(CapsuleSweepResult), result);

    internal static void SameBits(CapsuleSweepResult expected, CapsuleSweepResult actual)
    {
        Assert.Equal(expected.Status, actual.Status);
        Assert.Equal(BitConverter.SingleToInt32Bits(expected.ClearThroughDistance), BitConverter.SingleToInt32Bits(actual.ClearThroughDistance));
        Assert.Equal(BitConverter.SingleToInt32Bits(expected.CertifiedErrorMetres), BitConverter.SingleToInt32Bits(actual.CertifiedErrorMetres));
        Assert.Equal(expected.ImpactDistance.HasValue, actual.ImpactDistance.HasValue);
        if (expected.ImpactDistance is float impact)
            Assert.Equal(BitConverter.SingleToInt32Bits(impact), BitConverter.SingleToInt32Bits(actual.ImpactDistance!.Value));
    }
}
