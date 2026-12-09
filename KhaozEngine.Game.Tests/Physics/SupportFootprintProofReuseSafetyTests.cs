using System.Linq;
using System.Numerics;
using KhaozEngine.Physics;
using Xunit;

namespace KhaozEngine.Tests.Physics;

public sealed class SupportFootprintProofReuseSafetyTests
{
    [Fact, Trait("Category", "NativePhysics")]
    public void JoinWordBoundaryKeepsTheCompleteFootprint()
    {
        using var fixture = new SupportFootprintProofReuseFixture(PhysicsBackendWorlds.CreateDefault(Vector3.Zero), empty: true);
        var plane = new TriangleMeshShape([new(-2, 0, -2), new(2, 0, -2), new(0, 0, 2)], [0, 1, 2]);
        for (int i = 0; i < 65; i++)
            fixture.Physics.AddStatic(plane, Pose.Identity);
        var roof = fixture.Physics.AddStatic(plane, Pose.At(new(0, 0.25f, 0)));
        using var lease = ((IPhysicsQueryLeaseSource)fixture.Physics).AcquireQueryReadLease();
        var result = fixture.Query(lease);
        Assert.Equal(CapsuleFeatureStatus.Complete, result.Status);
        Assert.Equal(66, result.Members);
        Assert.Equal(66, fixture.Members.Take(result.Members).Select(member => (member.Static, member.ElementId)).Distinct().Count());
        Assert.Equal(2, result.JoinWordsPerRow);
        Assert.Equal(roof, fixture.Members[65].Static);
        Assert.NotEqual(0UL, fixture.Joins[63 * 2 + 1] & 1UL);
        Assert.NotEqual(0UL, fixture.Joins[64 * 2] & (1UL << 63));
        Assert.Equal(0UL, fixture.Joins[65 * 2]);
        Assert.Equal(0UL, fixture.Joins[65 * 2 + 1]);
    }
}
