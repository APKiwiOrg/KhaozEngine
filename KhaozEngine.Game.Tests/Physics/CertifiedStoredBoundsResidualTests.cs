using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Physics;
using Xunit;
using static KhaozEngine.Tests.Physics.CertifiedGeneralSweepFixture;

namespace KhaozEngine.Tests.Physics;

public sealed class CertifiedStoredBoundsResidualTests
{
    public static IEnumerable<object[]> Routes()
    {
        foreach (bool view in new[] { false, true })
            foreach (bool dimensions in new[] { false, true })
                yield return [view, dimensions];
    }

    [Theory]
    [MemberData(nameof(Routes))]
    public void OriginalIdentityAperturePrunes4097SeparatedBoxes(bool view, bool dimensions)
    {
        using var world = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        for (int i = 0; i < 4097; i++)
            world.AddStatic(new BoxShape(new(0.25f)), Pose.At(new(0.625f, 0, 0)));
        StaticHandle[]? exclusions = view
            ? [world.AddStatic(new BoxShape(new(0.25f)), Pose.At(new(0, 10, 0)))] : null;
        CapsuleSweepResult result = Read(world, Vector3.Zero, new(0, 0, 0.125f),
            length: 0, useDimensions: dimensions, exclusions: exclusions);
        SameBits(new(CapsuleSweepStatus.Clear, 0.125f, null, 0), result);
    }
}
