using System.Linq;
using System.Numerics;
using KhaozEngine.Physics;
using Xunit;

namespace KhaozEngine.Tests.Physics;

public partial class SupportFootprintTests
{
    [Fact]
    [Trait("Category", "PhysicsParity")]
    public void WarmInstalledGeometryRechecksSelectedExclusionsAndRebasesBeforeReuse()
    {
        using var world = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        var owner = world.AddStatic(new BoxShape(new(2, 1, 2)), Pose.At(new(0, -1, 0)));
        var members = new SupportFootprintMember[256];
        var joins = new ulong[1024];
        var source = Assert.IsAssignableFrom<IPhysicsQueryLeaseSource>(world);
        using var excluded = world.CreateQueryViewExcludingStatics([owner]);
        using (var lease = source.AcquireQueryReadLease())
            CheckTop(owner, 0, Capability(world).QuerySupportFootprint(lease, Request(), members, joins));
        using (var hiddenLease = Assert.IsAssignableFrom<IPhysicsQueryLeaseSource>(excluded).AcquireQueryReadLease())
        {
            var hidden = Capability(excluded).QuerySupportFootprint(hiddenLease, Request(), members, joins);
            Assert.Equal(CapsuleFeatureStatus.Complete, hidden.Status);
            Assert.Equal(0, hidden.Members);
        }
        using (var lease = source.AcquireQueryReadLease())
            CheckTop(owner, 0, Capability(world).QuerySupportFootprint(lease, Request(), members, joins));
        world.Rebase(new(0, 0.125f, 0));
        using (var lease = source.AcquireQueryReadLease())
        {
            var rebased = Capability(world).QuerySupportFootprint(lease, Request(), members, joins);
            CheckTop(owner, -0.125, rebased);
        }
        world.RemoveStatic(owner);
        var replacement = world.AddStatic(new BoxShape(new(2, 1, 2)), Pose.At(new(0, -0.875f, 0)));
        using var next = source.AcquireQueryReadLease();
        var replaced = Capability(world).QuerySupportFootprint(next, Request(), members, joins);
        CheckTop(replacement, 0.125, replaced);

        void CheckTop(StaticHandle expectedOwner, double expectedHeight, SupportFootprintResult result)
        {
            Assert.Equal(CapsuleFeatureStatus.Complete, result.Status);
            var top = Assert.Single(members.Take(result.Members));
            Assert.Equal(expectedOwner, top.Static);
            Assert.True(top.HasDiscMaximum);
            Assert.True(top.DiscHeightLower <= expectedHeight);
            Assert.Equal(expectedHeight, top.DiscHeightUpper);
        }
    }
}
