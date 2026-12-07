using System;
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

    public static IEnumerable<object[]> CylinderRows() => PhysicsBackendWorlds.WithBackends([[false], [true]]);

    [Theory, MemberData(nameof(CylinderRows)), Trait("Category", "PhysicsParity")]
    public void BaseAlignedCylinderFixtureKeepsBothCapPlanes(bool rotated, bool candidate)
    {
        var basePoint = new Vector3(2, -1, 3);
        Vector3 axis = rotated ? Vector3.UnitZ : Vector3.UnitY;
        Quaternion rotation = rotated ? new(0.5f, 0.5f, 0.5f, 0.5f) : Quaternion.Identity;
        var cylinder = new CylinderShape(0.5f, 1);
        using var scene = new SupportFootprintScene(candidate);
        StaticHandle owner = scene.InstallFixture(cylinder, new Pose(basePoint, rotation), Represented(rotation));

        var captured = new List<PhysicsEvidenceFace>();
        var world = Assert.IsAssignableFrom<IPhysicsStaticEvidence>(scene.Physics);
        using var read = Assert.IsAssignableFrom<IPhysicsQueryLeaseSource>(scene.Physics).AcquireQueryReadLease();
        var status = world.CaptureStaticEvidence(read, basePoint - new Vector3(2), basePoint + new Vector3(2), 3, Visit);
        Assert.Equal(PhysicsEvidenceStatus.Complete, status);
        var installed = Assert.Single(captured);
        Assert.Equal(owner, installed.Static);
        Assert.Equal(PhysicsEvidenceKind.Cylinder, installed.Kind);
        Assert.Equal(basePoint + axis * 0.5f, installed.Pose.Position);
        Assert.Equal(0.5f, installed.HalfLength);

        Assert.Equal(3, scene.Curves.Count);
        AssertCap(OracleSurface.CylinderTop, basePoint + axis, axis);
        AssertCap(OracleSurface.CylinderBottom, basePoint, -axis);

        void AssertCap(OracleSurface surface, Vector3 expectedPoint, Vector3 outward)
        {
            var cap = Assert.Single(scene.Curves, part => part.Surface == surface);
            Assert.Equal(owner, cap.Static);
            var contact = cap.Closest(OracleVector.From(expectedPoint + outward));
            Assert.Equal(OracleVector.From(expectedPoint), contact.Witness);
            Assert.Equal(OracleVector.From(outward), contact.Normal);
        }

        bool Visit(in PhysicsEvidenceFace face, ReadOnlySpan<PhysicsEvidencePoint> vertices)
        {
            captured.Add(face);
            return true;
        }
    }

    [Theory, MemberData(nameof(PhysicsBackendWorlds.Backends), MemberType = typeof(PhysicsBackendWorlds))]
    [Trait("Category", "PhysicsParity")]
    public void AuthoredFixtureRefusesCompoundBeforeInstallingAnyLeaf(bool candidate)
    {
        var box = new BoxShape(new(0.5f));
        var compound = new CompoundShape([
            new(box, Pose.Identity),
            new(new CylinderShape(0.25f, 1), Pose.At(new(3, 0, 0))),
        ]);
        using var scene = new SupportFootprintScene(candidate);
        M basis = Represented(Quaternion.Identity);
        var origin = new Vector3(0, 2, 0);

        Assert.Throws<NotSupportedException>(() => scene.InstallFixture(compound, Pose.Identity, basis));
        Assert.Empty(scene.Faces);
        Assert.Empty(scene.Curves);
        Assert.False(scene.Physics.Raycast(origin, -Vector3.UnitY, 4, out _));

        StaticHandle control = scene.InstallFixture(box, Pose.Identity, basis);
        Assert.True(scene.Physics.Raycast(origin, -Vector3.UnitY, 4, out var hit));
        Assert.Equal(control, hit.Body);
    }
}
