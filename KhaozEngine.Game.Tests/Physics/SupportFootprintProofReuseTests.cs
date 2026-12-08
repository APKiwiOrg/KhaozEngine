using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.Physics;
using Xunit;

namespace KhaozEngine.Tests.Physics;

public sealed class SupportFootprintProofReuseTests
{
    [Fact]
    [Trait("Category", "PhysicsParity")]
    public void WorldDeclaresExactFootprintReuseCapability()
    {
        using var fixture = new SupportFootprintProofReuseFixture(PhysicsBackendWorlds.CreateDefault(Vector3.Zero));
        var world = fixture.Physics;
        Assert.IsNotAssignableFrom<IPhysicsSupportFootprintReuseSource>(world);
        var leases = Assert.IsAssignableFrom<IPhysicsQueryLeaseSource>(world);
        long[] first;
        using (var lease = leases.AcquireQueryReadLease())
        {
            var result = fixture.Query(lease);
            Assert.Equal(CapsuleFeatureStatus.Complete, result.Status);
            Assert.NotEmpty(fixture.Members.Take(result.Members));
            first = fixture.Bits(result);
        }
        using (var lease = leases.AcquireQueryReadLease())
        {
            var result = fixture.Query(lease);
            Assert.Equal(CapsuleFeatureStatus.Complete, result.Status);
            Assert.Same(world, result.QueryWorld);
            Assert.Same(lease, result.Lease);
            Assert.Equal(first, fixture.Bits(result));
        }
    }

    [Fact]
    public void DomainUsesReferenceIdentityAndRejectsNullTokens()
    {
        var profile = new string('p', 1);
        var source = new string('s', 1);
        var domain = new SupportFootprintReuseDomain(profile, source);
        Assert.Equal(domain, new SupportFootprintReuseDomain(profile, source));
        Assert.NotEqual(domain, new SupportFootprintReuseDomain(new string('p', 1), source));
        Assert.NotEqual(domain, new SupportFootprintReuseDomain(profile, new string('s', 1)));
        Assert.Throws<ArgumentNullException>(() => new SupportFootprintReuseDomain(null!, source));
        Assert.Throws<ArgumentNullException>(() => new SupportFootprintReuseDomain(profile, null!));
    }
}
