using System.Collections.Generic;
using KhaozEngine.Physics;
using Xunit;

namespace KhaozEngine.Tests.Physics;

public partial class SupportFootprintTests
{
    public static IEnumerable<object[]> SlopedPartitions() =>
        [[FootprintPartition.Boxes], [FootprintPartition.Hulls], [FootprintPartition.Compound], [FootprintPartition.Mesh]];

    [Theory, MemberData(nameof(SlopedPartitions))]
    [Trait("Category", "PhysicsParity")]
    public void InstalledSlopedFacesResolveAcrossPartitions(FootprintPartition partition)
    {
        foreach (float slope in new[] { 50f, 60f, 70f })
        {
            using var scene = SupportFootprintScenes.HiddenCrate(partition, slope: slope);
            var request = Request();
            using var lease = Assert.IsAssignableFrom<IPhysicsQueryLeaseSource>(scene.Physics).AcquireQueryReadLease();
            var members = new SupportFootprintMember[256];
            var joins = new ulong[1024];
            var result = Capability(scene.Physics).QuerySupportFootprint(lease, request, members, joins);
            CheckQueryOracle(scene, request, result, members, joins);
        }
    }
}
