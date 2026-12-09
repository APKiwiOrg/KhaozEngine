using System;
using System.Numerics;
using KhaozEngine.Physics;
using Xunit;

namespace KhaozEngine.Tests.Physics;

/// <summary>Ignored overlaps cannot contaminate later penetration results or strand query scratch.</summary>
public sealed class PenetrationEligibilityTests
{
    static readonly CapsuleShape Capsule = new(0.5f, 1f);
    static readonly BoxShape Box = new(new Vector3(0.5f));

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void IgnoredOverlapReturnsZeroAcrossEligibleQueries(bool excluded, bool leased)
    {
        using var world = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        StaticHandle[] hidden = [];
        if (excluded) hidden = [world.AddStatic(Box, Pose.Identity)];
        else world.AddDynamic(Box, Pose.Identity, DynamicBodyDescription.WithMass(1f));
        world.AddStatic(Box, Pose.At(new Vector3(10.75f, 0f, 0f)));
        using IPhysicsWorldQueryView view = world.CreateQueryViewExcludingStatics(hidden);
        using IPhysicsQueryLease? lease = leased ? ((IPhysicsQueryLeaseSource)world).AcquireQueryReadLease() : null;
        Assert.False(view.ComputePenetration(Capsule, Pose.At(new Vector3(100f)), out Vector3 empty));
        AssertZeroBits(empty);

        Assert.False(view.ComputePenetration(Capsule, Pose.Identity, out Vector3 ignored));
        AssertZeroBits(ignored);
        Assert.True(view.ComputePenetration(Capsule, Pose.At(new Vector3(10f, 0f, 0f)), out Vector3 hit));
        // The right box begins at x=10.25, leaving exactly 0.25 of capsule penetration.
        Assert.Equal(new Vector3(-0.25f, 0f, 0f), hit);
        AssertBits(unchecked((int)0xBE800000), hit);
        Assert.False(view.ComputePenetration(Capsule, Pose.Identity, out Vector3 afterHit));
        AssertZeroBits(afterHit);
        lease?.AssertCurrent();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EqualDepthEligibleWallsKeepTheirTieWinnerAmongIgnoredOverlaps(bool reverse)
    {
        using var world = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        StaticHandle hidden = world.AddStatic(new BoxShape(new Vector3(4f)), Pose.Identity);
        float first = reverse ? 0.75f : -0.75f;
        world.AddStatic(Box, Pose.At(new Vector3(first, 0f, 0f)));
        world.AddStatic(Box, Pose.At(new Vector3(-first, 0f, 0f)));
        world.AddDynamic(Box, Pose.Identity, DynamicBodyDescription.WithMass(1f));
        using IPhysicsWorldQueryView view = world.CreateQueryViewExcludingStatics([hidden]);
        using IPhysicsQueryLease lease = ((IPhysicsQueryLeaseSource)world).AcquireQueryReadLease();
        Assert.True(view.ComputePenetration(Capsule, Pose.Identity, out Vector3 hit));
        Assert.Equal(new Vector3(reverse ? -0.25f : 0.25f, 0f, 0f), hit);
        AssertBits(reverse ? unchecked((int)0xBE800000) : 0x3E800000, hit);
        lease.AssertCurrent();
    }

    static void AssertZeroBits(Vector3 value) => AssertBits(0, value);

    static void AssertBits(int x, Vector3 value)
    {
        Assert.Equal(x, BitConverter.SingleToInt32Bits(value.X));
        Assert.Equal(0, BitConverter.SingleToInt32Bits(value.Y));
        Assert.Equal(0, BitConverter.SingleToInt32Bits(value.Z));
    }
}
