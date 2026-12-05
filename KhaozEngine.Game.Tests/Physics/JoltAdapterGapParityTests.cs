using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using Xunit;

namespace KhaozEngine.Tests.Physics;

public sealed class JoltAdapterGapParityTests
{
    public static IEnumerable<object[]> ThinSlabs() => PhysicsBackendWorlds.WithBackends([[false], [true]]);
    public static IEnumerable<object[]> DenseScenes() => PhysicsBackendWorlds.WithBackends([[false], [true]]);

    [Theory, MemberData(nameof(ThinSlabs)), Trait("Category", "PhysicsParity")]
    public void ThinSlabCertifiesGrazingAndClosedEndpointContacts(bool endpoint, bool candidate)
    {
        const float radius = 0.3f, capsuleLength = 0.9f, half = 0.0005f;
        float z = endpoint ? 0 : radius + half - 0.0001f;
        float travel = endpoint ? radius : 2;
        var centre = new Vector3(endpoint ? half : 0, 0, 0);
        var start = new Vector3(endpoint ? -2 * radius : -1, 0, z);
        var probe = new CapsuleShape(radius, capsuleLength);
        using var world = PhysicsBackendWorlds.Create(candidate, Vector3.Zero);
        var owner = world.AddStatic(new BoxShape(new(half, 1, half)), Pose.At(centre));
        using var view = world.CreateQueryViewExcludingStatics([]);
        using var read = ((IPhysicsQueryLeaseSource)view).AcquireQueryReadLease();
        var sweep = ((IPhysicsCapsuleSweep)view).SweepCapsuleCertified(
            probe, Pose.At(start), travel * Vector3.UnitX, QueryFilter.StaticsOnly);
        var contacts = new CapsuleContact[16];
        var witness = endpoint ? start + travel * Vector3.UnitX : centre with { Z = z };
        var result = ((IPhysicsCapsuleContacts)view).QueryCapsuleContacts(
            probe, Pose.At(witness), 0.002f, contacts, QueryFilter.StaticsOnly);

        Assert.True(result.Complete);
        read.AssertCurrent();
        double outsideZ = Math.Max(0d, z - (double)half);
        double entry = centre.X - (double)half - Math.Sqrt((double)radius * radius - outsideZ * outsideZ) - start.X;
        CertifiedGeneralSweepFixture.HitContains(sweep, entry, entry);
        Assert.InRange(result.CertifiedErrorMetres, 0, 0.001f);
        Vector3 normal = endpoint ? -Vector3.UnitX : Vector3.UnitZ;
        double separation = endpoint ? 0 : outsideZ - radius;
        Assert.Contains(contacts.Take(result.Written), contact =>
            contact.BodyHandle == owner.Value && Vector3.Dot(contact.Normal, normal) > 0.99f &&
            Math.Abs(contact.Separation - separation) <= result.CertifiedErrorMetres);
    }

    [Theory, MemberData(nameof(DenseScenes)), Trait("Category", "PhysicsParity")]
    public void SeparatedInventoryDoesNotConsumeTheApertureBudget(bool rotated, bool candidate)
    {
        using var world = candidate
            ? JoltPhysicsWorld.Create(JoltWorldOptions.Default with { Gravity = Vector3.Zero, BodyCapacity = 4100 })
            : PhysicsBackendWorlds.Create(candidate, Vector3.Zero);
        var box = new BoxShape(new(0.25f));
        var separated = rotated
            ? new Pose(new(20, 0, 0), new(0.5f, 0.5f, 0.5f, 0.5f))
            : Pose.At(new(0.625f, 0, 0));
        for (int i = 0; i < 4097; i++) world.AddStatic(box, separated);
        var decoy = world.AddStatic(box, Pose.Identity);
        using var view = world.CreateQueryViewExcludingStatics([decoy]);
        using var read = ((IPhysicsQueryLeaseSource)view).AcquireQueryReadLease();
        var result = ((IPhysicsCapsuleGeometryQueries)view).SweepCapsuleCertified(
            new CapsuleQueryDimensions(0.25f, 0), Pose.Identity, new(0, 0, 0.125f), QueryFilter.StaticsOnly);
        read.AssertCurrent();
        Assert.Equal(new CapsuleSweepResult(CapsuleSweepStatus.Clear, 0.125f, null, 0), result);
    }
}
