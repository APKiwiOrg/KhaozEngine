using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Physics;
using Xunit;

namespace KhaozEngine.Tests.Physics;

public sealed class SupportFootprintInstallationParityTests
{
    public static IEnumerable<object[]> NestedRows() => PhysicsBackendWorlds.WithBackends([[false], [true]]);

    [Theory, MemberData(nameof(NestedRows)), Trait("Category", "PhysicsParity")]
    public void LeafOrderKeepsNestedCurvesOutOfThePolygonCapture(bool mixed, bool candidate)
    {
        var curve = new CapsuleShape(0.25f, 0.5f);
        var offset = Pose.At(new(0, -0.125f, 0));
        var capsule = new CompoundChild(curve, offset);
        var nested = new CompoundShape([capsule]);
        var leaf = new CompoundChild(candidate ? nested : curve, candidate ? offset : Pose.At(new(0, -0.25f, 0)));
        var box = new CompoundChild(new BoxShape(new(0.25f)), Pose.At(new(3, 0, 0)));
        var shape = new CompoundShape(mixed ? [box, leaf] : [leaf]);
        using var scene = new SupportFootprintScene(candidate);
        StaticHandle owner = scene.InstallCurvedFixture(shape, offset);
        var part = Assert.Single(scene.CurvedParts(owner));
        Assert.Equal(owner, part.Tangent.Static);
        Assert.Equal(mixed ? SupportNeighborhoodOracle.TangentLeafStride : 0, part.Tangent.ElementId);
        Assert.Equal(mixed ? 6 : 0, scene.Faces.Count);
        Assert.All(scene.Faces, face => Assert.Equal(owner, face.Static));

        using var lease = scene.AcquireQueryReadLease();
        var request = SupportFootprintTests.Request();
        var members = new SupportFootprintMember[256];
        var result = ((IPhysicsSupportFootprint)scene.Physics).QuerySupportFootprint(lease, request, members, new ulong[1024]);
        Assert.Equal(CapsuleFeatureStatus.Complete, result.Status);
        var cap = Assert.Single(members.Take(result.Members), member => member.Static == owner && member.HasDiscMaximum);
        Assert.Equal(part.Tangent.ElementId, cap.ElementId);
        var expected = SupportFootprintClosedFormOracle.Measure(part, request).Maximum;
        Assert.NotNull(expected);
        Assert.True(InstalledPoseOracle.R.From(cap.DiscHeightLower) <= expected.Value.Lower);
        Assert.True(InstalledPoseOracle.R.From(cap.DiscHeightUpper) >= expected.Value.Upper);
    }
}
