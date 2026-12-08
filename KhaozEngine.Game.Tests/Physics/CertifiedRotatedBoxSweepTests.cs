using System;
using System.Numerics;
using KhaozEngine.Physics;
using Xunit;
using static KhaozEngine.Tests.Physics.CertifiedGeneralSweepFixture;

namespace KhaozEngine.Tests.Physics;

[Collection("AllocSensitive")]
public sealed class CertifiedRotatedBoxSweepTests
{
    static readonly Quaternion Cyclic = new(0.5f, 0.5f, 0.5f, 0.5f);

    static T BoxWorld<T>(T world, Vector3? half = null) where T : IPhysicsWorld
    {
        world.AddStatic(new BoxShape(half ?? new(0.5f, 0.25f, 0.125f)), new Pose(Vector3.Zero, Cyclic));
        return world;
    }

    [Fact]
    public void RotatedBoxFaceEntryHasAContainingMetreBracket()
    {
        using var world = BoxWorld(PhysicsBackendWorlds.CreateDefault(Vector3.Zero));
        HitContains(Read(world, new(-2, 0, 0), new(4, 0, 0)), 1.625, 1.625);
    }

    [Fact]
    public void RotatedBoxRoundedCornerIsNotInflatedPlanes()
    {
        using var world = BoxWorld(PhysicsBackendWorlds.CreateDefault(Vector3.Zero));
        Clear(Read(world, new(0.3125f, 0, 0.4375f), new(0, 0.125f, 0)), 0.125f);
    }

    [Fact]
    public void RotatedBoxClosedStartAndStationaryCases()
    {
        using var world = BoxWorld(PhysicsBackendWorlds.CreateDefault(Vector3.Zero));
        foreach (Vector3 delta in new[] { Vector3.Zero, Vector3.UnitY, -Vector3.UnitX })
        {
            CapsuleSweepResult contact = Read(world, new(-0.375f, 0, 0), delta);
            Assert.Equal(CapsuleSweepStatus.Hit, contact.Status);
            Assert.Equal(0f, contact.ClearThroughDistance);
            Assert.Equal(0f, contact.ImpactDistance);
            Assert.InRange(contact.CertifiedErrorMetres, 0f, 0.001f);
        }
        Vector3 outside = new(MathF.BitDecrement(-0.375f), 0, 0);
        Clear(Read(world, outside, Vector3.Zero), 0);
        Clear(Read(world, outside, Vector3.UnitY), 1);
        HitContains(Read(world, Vector3.Zero, Vector3.Zero), 0, 0);
    }

    [Fact]
    public void RotatedBoxThinCrossingAndBudgetExhaustionPublishNoPrefix()
    {
        using var world = BoxWorld(PhysicsBackendWorlds.CreateDefault(Vector3.Zero), new(0.5f, 0.25f, 0.015625f));
        HitContains(Read(world, new(-2, 0, 0), new(4, 0, 0)), 1.734375, 1.734375);
    }
}
