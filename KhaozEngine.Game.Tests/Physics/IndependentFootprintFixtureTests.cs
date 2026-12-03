using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Tests.Locomotion.Contacts;
using Xunit;
using static KhaozEngine.Tests.Physics.InstalledPoseOracle;

namespace KhaozEngine.Tests.Physics;

public sealed class IndependentFootprintFixtureTests
{
    public static IEnumerable<object[]> FixtureRows() => PhysicsBackendWorlds.WithBackends([[false], [true]]);

    [Theory, MemberData(nameof(FixtureRows)), Trait("Category", "PhysicsParity")]
    public void AuthoredFixtureDerivesInstalledNeighborhoodAndSlopeBounds(bool curved, bool candidate)
    {
        PhysicsShape shape = curved ? new SphereShape(0.5f) : new BoxShape(new(0.5f));
        Pose pose = Pose.At(new(2, 0, -1));
        using var scene = new SupportFootprintScene(candidate);
        scene.InstallFixture(shape, pose, Represented(Quaternion.Identity));
        var geometry = RepresentedSupportScene.FromGeometry(shape, pose, scene.Faces, scene.Curves);
        Assert.Null(geometry.Fault);

        var question = new SupportEquivalenceQueryAnchor("fixture", Pose.At(new(2, 0.62890625f, -1)),
            0.125f, 0, 0.0078125f, new(2, -1), 0.8f, 0.5f, null, "");
        var capability = Assert.IsAssignableFrom<IPhysicsSupportNeighborhood>(scene.Physics);
        using IPhysicsQueryLease read = Assert.IsAssignableFrom<IPhysicsQueryLeaseSource>(scene.Physics).AcquireQueryReadLease();
        SupportElement[] elements = new SupportElement[1];
        ulong[] joins = new ulong[1];
        var result = capability.QuerySupportNeighborhood(read, new(question.Radius, 0), question.Pose,
            question.Band, elements, joins, QueryFilter.StaticsOnly);
        Assert.Equal(CapsuleFeatureStatus.Complete, result.Status);
        Assert.Equal(1, result.Elements);
        SupportEquivalenceRepresentedOracle.AssertAnswer(question, scene.Physics, read, geometry);
    }
}
