using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using KhaozEngine.Tests.Native;
using Xunit;
using static KhaozEngine.Tests.Physics.CertifiedGeneralSweepFixture;

namespace KhaozEngine.Tests.Physics;

public sealed class CertifiedDenseSweepTests
{
    [Theory, Trait("Category", "Native")]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void GeneralTraversalDoesNotCountIdentityLeavesInItsPaddedFringe(bool view, bool dimensions) =>
        SameBits(new(CapsuleSweepStatus.Clear, 0.125f, null, 0), ReadDenseScene(view, dimensions, 0.500001f));

    [Theory, Trait("Category", "Native")]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void IntersectingIdentityLeavesExhaustTheBudgetWithoutAPrefix(bool view, bool dimensions) =>
        Refused(ReadDenseScene(view, dimensions, 0.5f));

    static CapsuleSweepResult ReadDenseScene(bool view, bool dimensions, float boxX)
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default with { Gravity = Vector3.Zero });
        for (int i = 0; i < 4097; i++)
            world.AddStatic(new BoxShape(new(0.25f)), Pose.At(new(boxX, 0, 0)));
        world.AddStatic(new SphereShape(1), Pose.At(new(4, 0, 0)));
        StaticHandle[]? exclusions = view
            ? [world.AddStatic(new BoxShape(new(0.25f)), Pose.At(new(0, 10, 0)))] : null;
        return Read(world, Vector3.Zero, new(0, 0, 0.125f), length: 0, useDimensions: dimensions,
            exclusions: exclusions);
    }
}
