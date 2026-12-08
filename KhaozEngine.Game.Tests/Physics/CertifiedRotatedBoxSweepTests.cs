using System;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using Xunit;
using static KhaozEngine.Tests.Physics.CertifiedGeneralSweepFixture;
using static KhaozEngine.Tests.Physics.InstalledPoseOracle;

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

    [Theory]
    [InlineData(0f)]
    [InlineData(0.6f)]
    [Trait("Category", "PhysicsParity")]
    public void RepresentedNonorthogonalBoxContainsFaceEdgeAndCornerEntries(float cylinderLength)
    {
        var half = new Vector3(0.1f, 0.1f, 0.2f);
        var authored = new Pose(new(0.28660256f, 0.2f, 0), new(0, 0, 0.5f, 0.8660254f));
        using var world = (JoltPhysicsWorld)PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        StaticHandle owner = world.AddStatic(new BoxShape(half), authored);
        var installed = Assert.Single(world.CopyLiveLeafBounds());
        Assert.Equal((ulong)owner.Value, installed.logical_id);
        Assert.Equal(authored.Position, new Vector3(installed.pose.position.x, installed.pose.position.y, installed.pose.position.z));
        var q = installed.pose.orientation;
        var pose = new Pose(authored.Position, new Quaternion(q.x, q.y, q.z, q.w));
        var basis = JoltRepresented(pose.Orientation);
        Assert.NotEqual(basis.Inverse(V.UnitX), basis.Transpose.Apply(V.UnitX));

        var shape = new CapsuleShape(0.0625f, cylinderLength);
        Vector3 motion = new(0, 0, 2);
        foreach (Vector3 localStart in new[] { new Vector3(0, 0, -1), new Vector3(half.X + 0.03125f, 0, -1),
            new Vector3(half.X + 0.03125f, half.Y + 0.03125f, -1) })
        {
            Vector3 start = pose.Position + Vector3.Transform(localStart, pose.Orientation);
            var expected = CertifiedSweepExactOracle.RepresentedBoxEntry(half, pose.Position, basis, start, shape.Radius,
                cylinderLength * 0.5f, motion);
            var result = Read(world, start, motion, shape.Radius, cylinderLength);
            HitContains(result, expected.Lower, expected.Upper);
            CertifiedSweepAllocationTests.AssertWarmSweepOverloads(world, shape, Pose.At(start), motion, result);
        }
    }
}

internal static partial class CertifiedSweepExactOracle
{
    internal static (double Lower, double Upper) RepresentedBoxEntry(Vector3 half, Vector3 position, M basis,
        Vector3 centre, float radius, float halfCylinderLength, Vector3 delta)
    {
        var corners = new V[16];
        V translation = V.From(position);
        V axis = V.UnitY * R.From(halfCylinderLength);
        for (int i = 0; i < 8; i++)
        {
            V local = V.From(new Vector3((i & 1) == 0 ? -half.X : half.X,
                (i & 2) == 0 ? -half.Y : half.Y, (i & 4) == 0 ? -half.Z : half.Z));
            V world = basis.Apply(local) + translation;
            corners[2 * i] = world - axis;
            corners[2 * i + 1] = world + axis;
        }
        return Entry(corners, centre, radius, delta);
    }
}
