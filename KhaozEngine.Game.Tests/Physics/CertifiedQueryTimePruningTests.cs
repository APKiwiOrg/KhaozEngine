using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Bepu;
using Xunit;
using static KhaozEngine.Tests.Physics.CertifiedGeneralSweepFixture;

namespace KhaozEngine.Tests.Physics;

public sealed class CertifiedQueryTimePruningTests
{
    public static IEnumerable<object[]> Routes() => CertifiedStoredBoundsResidualTests.Routes();

    [Theory]
    [MemberData(nameof(Routes))]
    public void DenseSeparatedGeneralContentDoesNotExhaustTheAperture(bool view, bool dimensions)
    {
        using var world = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        for (int i = 0; i < 4097; i++)
            world.AddStatic(new BoxShape(new(0.25f)), new(new(20, 0, 0), new(0.5f, 0.5f, 0.5f, 0.5f)));
        SameBits(new(CapsuleSweepStatus.Clear, 0.125f, null, 0), Read(world, Vector3.Zero,
            new(0, 0, 0.125f), length: 0, useDimensions: dimensions, exclusions: view ? [Decoy(world)] : null));
    }

    [Theory]
    [MemberData(nameof(Routes))]
    public void GeneralTraversalDoesNotCountIdentityLeavesInItsPaddedFringe(bool view, bool dimensions)
    {
        using var world = new BepuPhysicsWorld(Vector3.Zero);
        for (int i = 0; i < 4097; i++)
            world.AddStatic(new BoxShape(new(0.25f)), Pose.At(new(0.500001f, 0, 0)));
        world.AddStatic(new SphereShape(1), Pose.At(new(4, 0, 0)));
        SameBits(new(CapsuleSweepStatus.Clear, 0.125f, null, 0), Read(world, Vector3.Zero,
            new(0, 0, 0.125f), length: 0, useDimensions: dimensions, exclusions: view ? [Decoy(world)] : null));
    }

    static StaticHandle Decoy(IPhysicsWorld world) => world.AddStatic(new BoxShape(new(0.25f)), Pose.At(new(0, 10, 0)));
}
