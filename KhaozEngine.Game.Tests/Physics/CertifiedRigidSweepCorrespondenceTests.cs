using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Physics;
using Xunit;
using static KhaozEngine.Tests.Physics.CertifiedGeneralSweepFixture;
using static KhaozEngine.Tests.Physics.InstalledPoseOracle;

namespace KhaozEngine.Tests.Physics;

[Collection("AllocSensitive")]
public sealed class CertifiedRigidSweepCorrespondenceTests
{
    [Trait("Category", "PhysicsParity")]
    [Fact]
    public void RotatedBoxRigidRootSubtractionCannotPublishClear()
    {
        using var world = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        var handle = world.AddStatic(new BoxShape(new(2, 2, 1024)), new Pose(new(1024, 0, 0), new(0.5f, 0.5f, 0.5f, 0.5f)));
        Vector3 centre = new(-0.25001f, 0, 0), delta = new(0, 0.125f, 0);
        // The cyclic map sends local Z to world X. The near face is exactly world X = 0.
        Assert.True(-(double)centre.X > 0.25);

        var capsule = new CapsuleShape(0.25f, 0f);
        Refused(CertifiedCapsuleSweepTests.Read(world, Pose.At(centre), delta, capsule));
        using var lease = ((IPhysicsQueryLeaseSource)world).AcquireQueryReadLease();
        var queries = Assert.IsAssignableFrom<IPhysicsCapsuleGeometryQueries>(world);
        Refused(queries.SweepCapsuleCertified(new CapsuleQueryDimensions(0.25f, 0), Pose.At(centre), delta));
        lease.AssertCurrent();
    }
}
