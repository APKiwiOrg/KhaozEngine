using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Physics;
using Xunit;
using static KhaozEngine.Tests.Physics.CertifiedGeneralSweepFixture;

namespace KhaozEngine.Tests.Physics;

public sealed class CertifiedOperationalPruningTests
{
    public static IEnumerable<object[]> RootRoutes()
    {
        foreach (string family in new[] { "sphere", "capsule", "cylinder", "box", "hull", "mesh" })
            foreach (bool view in new[] { false, true })
                foreach (bool dimensions in new[] { false, true })
                    yield return [family, view, dimensions];
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void UnboundedOperationalEnclosureRetainsCandidatesForLeafRefusal(bool view, bool dimensions)
    {
        using var world = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        world.AddStatic(new SphereShape(1), Pose.At(new(-1.25001f, 0, 0)));
        Vector3 centre = new(float.MaxValue / 32, 0, 0);
        // The original aperture remains finite, but the operational spacing account
        // reaches the binary32 range boundary. It cannot authorize any exclusion.
        Assert.True(CapsuleSweepAperture.TryCreate(centre, 0.25f, 0, -centre, out _, out _));
        Assert.Equal(0f, (-1.25001f - centre.X) + centre.X);
        Refused(Read(world, centre, -centre, length: 0, useDimensions: dimensions,
            exclusions: view ? [Decoy(world)] : null));
    }

    static StaticHandle Decoy(IPhysicsWorld world) =>
        world.AddStatic(new BoxShape(new(0.25f)), Pose.At(new(0, 10, 0)));
}
