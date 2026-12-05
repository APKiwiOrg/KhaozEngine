using System.Numerics;
using KhaozEngine.Physics;
using Xunit;

namespace KhaozEngine.Tests.Physics;

public class QueryLeaseCaptureParityTests
{
    [Theory]
    [Trait("Category", "PhysicsParity")]
    [MemberData(nameof(PhysicsBackendWorlds.Backends), MemberType = typeof(PhysicsBackendWorlds))]
    public void WorldAndViewLeasesBelongToTheirActiveCapture(bool candidate)
    {
        using var world = PhysicsBackendWorlds.Create(candidate, Vector3.Zero);
        using var view = world.CreateQueryViewExcludingStatics([]);
        var worldLeases = (IPhysicsQueryLeaseSource)world;
        var viewLeases = (IPhysicsQueryLeaseSource)view;
        const SupportQueryCounter counter = SupportQueryCounter.PhysicsLeases;

        using var worldCapture = SupportQueryCapture.Begin("world");
        using (var read = worldLeases.AcquireQueryReadLease())
            read.AssertCurrent();
        using (var viewCapture = SupportQueryCapture.Begin("view"))
        {
            using (var read = viewLeases.AcquireQueryReadLease())
                read.AssertCurrent();
            Assert.Equal(1, viewCapture.Snapshot().ByLabel["view"][counter]);
        }
        AssertDirectTickLeaseCurrent(world, worldLeases);

        var result = worldCapture.Snapshot();
        Assert.Equal(2, result.ByLabel["world"][counter]);
        Assert.Equal(1, result.ByLabel["view"][counter]);
        Assert.Equal(3, result.Total[counter]);
    }

    private static void AssertDirectTickLeaseCurrent(IPhysicsWorld world, IPhysicsQueryLeaseSource leases)
    {
        if (world is IPhysicsTransientQueryLeaseSource transient)
        {
            using var borrowed = transient.AcquireTransientQueryLease();
            borrowed.AssertCurrent();
            return;
        }
        using var owned = leases.AcquireQueryReadLease();
        owned.AssertCurrent();
    }
}
