using System.Numerics;
using KhaozEngine.Physics;
using Xunit;

namespace KhaozEngine.Tests.Physics;

[Collection("AllocSensitive")]
public sealed class PhysicsRebaseWorkTests
{
    [Trait("Category", "PhysicsParity")]
    [Fact]
    public void Rebase_AllocatesNothing_AtAResidentStreamingScale()
    {
        using IPhysicsWorld world = PhysicsRebaseResidentWorld.Warm(PhysicsBackendWorlds.CreateDefault());
        long allocated = AllocationMeasurement.Measure("two warmed rebases", () =>
        {
            world.Rebase(PhysicsRebaseResidentWorld.Shift);
            world.Rebase(Vector3.Zero);
        });
        Assert.True(allocated == 0, $"Two warmed rebases allocated {allocated} managed bytes. Expected zero.");
    }

}
