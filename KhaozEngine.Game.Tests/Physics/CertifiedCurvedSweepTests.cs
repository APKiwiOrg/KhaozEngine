using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Physics;
using Xunit;
using static KhaozEngine.Tests.Physics.CertifiedGeneralSweepFixture;

namespace KhaozEngine.Tests.Physics;

public sealed class CertifiedCurvedSweepTests
{
    public static IEnumerable<object[]> Rows() => CurvedCases();

    static IEnumerable<object[]> CurvedCases()
    {
        foreach (string family in new[] { "sphere", "capsule", "cylinder" })
            foreach (float radius in new[] { 0.1f, 0.15f, 0.3f })
                foreach (int turn in new[] { 0, 1, 2 })
                    yield return [family, radius, turn];
    }

    internal static PhysicsShape Shape(string family, float radius, float length = 1) => family switch
    {
        "sphere" => new SphereShape(radius),
        "capsule" => new CapsuleShape(radius, length),
        "cylinder" => new CylinderShape(radius, length),
        _ => throw new ArgumentOutOfRangeException(nameof(family))
    };

    // Exact signed permutations preserve the independent closed boundary fixtures. The real
    // rounded quarter turns are separately exercised by the inherited lying-log installations.
    internal static Quaternion Turn(int turn) => turn switch
    {
        0 => Quaternion.Identity,
        1 => new(0.5f, 0.5f, 0.5f, 0.5f),
        _ => new(-0.5f, -0.5f, -0.5f, 0.5f)
    };

    internal static Pose Centred(string family, float length, Quaternion rotation, Vector3 centre = default) =>
        new(centre - (family == "cylinder" ? Vector3.Transform(new(0, length * 0.5f, 0), rotation) : Vector3.Zero), rotation);

    [Theory]
    [MemberData(nameof(Rows)), Trait("Category", "PhysicsParity")]
    public void CurvedLeavesSweepMatchesIndependentOracle(string family, float radius, int turn)
    {
        using var world = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        Quaternion rotation = Turn(turn);
        PhysicsShape shape = Shape(family, radius);
        world.AddStatic(shape, Centred(family, 1, rotation));
        Vector3 axis = Vector3.Transform(Vector3.UnitY, rotation);
        Vector3 across = axis.X == 0 ? Vector3.UnitX : Vector3.UnitZ;
        foreach (Vector3 direction in new[] { across, axis, Vector3.UnitY })
        {
            Vector3 start = -2 * direction, delta = 4 * direction;
            var oracle = CertifiedSweepExactOracle.CurvedEntry(shape, new(Vector3.Zero, rotation), start, 0.25f, delta);
            HitContains(Read(world, start, delta, length: 0), oracle.Lower, oracle.Upper);
            SameBits(Read(world, start, delta, length: 0), Read(world, start, delta, length: 0, useDimensions: true));
        }
        Clear(Read(world, 2 * across, across, length: 0), 1);
        HitContains(Read(world, Vector3.Zero, Vector3.Zero, length: 0), 0, 0);
        HitContains(Read(world, Vector3.Zero, across, length: 0), 0, 0);
        HitContains(Read(world, -2 * across, 4 * across, length: 1),
            2 - (double)radius - 0.25, 2 - (double)radius - 0.25);
    }

    public static IEnumerable<object[]> TangentFamilies() => [["sphere"], ["capsule"], ["cylinder"]];

    [Theory, MemberData(nameof(TangentFamilies)), Trait("Category", "PhysicsParity")]
    public void CurvedClosedTangenciesAndImmediateSeparatedNeighbors(string family)
    {
        using var world = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        world.AddStatic(Shape(family, 0.25f), Centred(family, 1, Quaternion.Identity));
        HitContains(Read(world, new(0.5f, 0, 0), Vector3.Zero, length: 0), 0, 0);
        HitContains(Read(world, new(0.5f, 0, 0), Vector3.UnitX, length: 0), 0, 0);
        Clear(Read(world, new(MathF.BitIncrement(0.5f), 0, 0), Vector3.Zero, length: 0), 0);
        // An isolated double root at t=1/3, with no negative interval.
        HitContains(Read(world, new(-1, 0, 0.5f), new(3, 0, 0), length: 0), 1, 1);
        HitContains(Read(world, new(-1, 0, 0), new(0.5f, 0, 0), length: 0), 0.5, 0.5);
    }

    [Fact]
    [Trait("Category", "PhysicsParity")]
    public void CylinderRimAndCapFeaturesAreComplete()
    {
        using var world = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        var cylinder = new CylinderShape(0.5f, 1);
        world.AddStatic(cylinder, Pose.At(new(0, -0.5f, 0)));
        // The first enters only the top cap. The second enters only the circular rim's
        // rounded configuration-space surface, outside both the disc and the finite side.
        foreach ((Vector3 start, Vector3 delta) in new[]
        {
            (new Vector3(0, 2, 0), new Vector3(0, -4, 0)),
            (new Vector3(0.65f, 2, 0), new Vector3(0, -4, 0))
        })
        {
            var oracle = CertifiedSweepExactOracle.CurvedEntry(cylinder, Pose.Identity, start, 0.25f, delta);
            HitContains(Read(world, start, delta, length: 0), oracle.Lower, oracle.Upper);
        }
        // A Pythagorean rim contact is exact, not a polygon vertex proposal.
        HitContains(Read(world, new(0.875f, 1, 0), Vector3.Zero, radius: 0.625f, length: 0), 0, 0);
    }
}
