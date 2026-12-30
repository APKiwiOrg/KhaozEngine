using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.Physics;
using Xunit;

namespace KhaozEngine.Tests.Physics;

public partial class SupportFootprintTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TiltedFiniteStrataPublishIndependentRoles(bool capsule)
    {
        using var scene = new SupportFootprintScene();
        var owner = scene.InstallCurvedFixture(capsule ? new CapsuleShape(0.25f, 1) : new CylinderShape(0.25f, 1),
            new(new(0, -0.25f, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 6)));
        using var lease = scene.AcquireQueryReadLease();
        var members = MemberSentinels(256);
        var joins = Enumerable.Repeat(73UL, 1024).ToArray();
        var result = Capability(scene.Physics).QuerySupportFootprint(lease, Request(), members, joins);
        Assert.Equal(CapsuleFeatureStatus.Complete, result.Status);
        var parts = scene.CurvedParts(owner);
        var expected = parts
            .Select(p => SupportFootprintOracle.Curved(p.Tangent, Request())).OfType<FootprintOracleMember>().ToArray();
        var actual = members.Take(result.Members).Where(m => m.Static == owner).ToArray();
        Assert.Equal(expected.Length, actual.Length);
        for (int i = 0; i < actual.Length; i++)
            CheckTiltedMember(actual[i], expected[i], parts.Single(p => p.Tangent.ElementId == actual[i].ElementId), Request());
    }
}
