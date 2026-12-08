using System;
using System.Numerics;
using KhaozEngine.Native.Interop;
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
    [Trait("Category", "NativePhysics")]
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

    internal static V[] MapInstalledHullVertices(JoltPhysicsWorld world, in khaoz_leaf_bounds placement)
    {
        Pose pose = CertifiedSweepLifetimeTests.InstalledPose(placement.pose);
        M basis = JoltRepresented(pose.Orientation);
        V translation = V.From(pose.Position);
        return Array.ConvertAll(world.CopyShapeVertices(placement.shape), vertex =>
            basis.Apply(V.From(new Vector3(vertex.position.x, vertex.position.y, vertex.position.z))) + translation);
    }

    internal static V[] MapInstalledBoxCorners(Vector3 half, Pose pose)
    {
        M basis = JoltRepresented(pose.Orientation);
        V translation = V.From(pose.Position);
        var corners = new V[8];
        for (int i = 0; i < corners.Length; i++)
        {
            V local = V.From(new Vector3((i & 1) == 0 ? -half.X : half.X,
                (i & 2) == 0 ? -half.Y : half.Y, (i & 4) == 0 ? -half.Z : half.Z));
            corners[i] = basis.Apply(local) + translation;
        }
        return corners;
    }

    internal static (double Lower, double Upper) SupportingFaceEntry(Vector3 centre, Vector3 displacement,
        float radius, float cylinderLength, V[] hull, V[] face)
    {
        Assert.True(face.Length >= 3);
        V anchor = face[0], start = V.From(centre), motion = V.From(displacement);
        V normal = V.Cross(face[1] - anchor, face[2] - anchor);
        if (V.Dot(start - anchor, normal) < R.Zero) normal *= new R(-1, 1);
        R normalSquared = normal.LengthSquared;
        Assert.True(normalSquared > R.Zero);
        Assert.True(cylinderLength == 0 || normal.Y == R.Zero);
        Assert.All(hull, point => Assert.True(V.Dot(point - anchor, normal) <= R.Zero));
        Assert.All(face, point => Assert.Equal(R.Zero, V.Dot(point - anchor, normal)));

        R separation = V.Dot(start - anchor, normal);
        R approach = -V.Dot(motion, normal);
        I magnitude = Root(normalSquared);
        R capsuleRadius = R.From(radius);
        Assert.True(approach > R.Zero);
        R lower = (separation - capsuleRadius * magnitude.Upper) / approach;
        R upper = (separation - capsuleRadius * magnitude.Lower) / approach;
        Assert.True(lower > R.Zero && lower <= upper && upper <= R.One);
        foreach (R endpoint in new[] { lower, upper })
        {
            V axis = start + motion * endpoint;
            V projection = axis - normal * (V.Dot(axis - anchor, normal) / normalSquared);
            int orientation = 0;
            for (int i = 0; i < face.Length; i++)
            {
                V a = face[i], b = face[(i + 1) % face.Length];
                int side = V.Dot(V.Cross(b - a, projection - a), normal).Numerator.Sign;
                Assert.NotEqual(0, side);
                if (orientation == 0) orientation = side;
                Assert.Equal(orientation, side);
            }
        }

        I length = Root(motion.LengthSquared);
        return (Down(lower * length.Lower), Up(upper * length.Upper));
    }

    internal static void AssertSeparatedByPlane(V[] target, Vector3 centre, Vector3 delta, float radius, V axis)
    {
        Assert.NotEmpty(target);
        Assert.Equal(R.One, axis.LengthSquared);
        R travel = V.Dot(V.From(delta), axis);
        R furthest = V.Dot(V.From(centre), axis) + (travel > R.Zero ? travel : R.Zero) + R.From(radius);
        Assert.All(target, point => Assert.True(furthest < V.Dot(point, axis)));
    }
}
