using System;
using System.Linq;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Physics;
using Xunit;

namespace KhaozEngine.Tests.Physics;

public class CapsuleSweepCharacterizationTests
{
    public static IEnumerable<object[]> CertifiedSweeps() => [["head-on"], ["clear"]];

    [Theory, MemberData(nameof(CertifiedSweeps)), Trait("Category", "PhysicsParity")]
    public void AuthoredSlabRetainsCertifiedEntryAndContactEvidence(string mode)
    {
        const float radius = 0.3f, length = 0.9f, half = 0.0005f;
        float z = mode switch
        {
            "grazing" => radius + half - 0.0001f,
            "clear" => radius + half + 0.01f,
            _ => 0f
        };
        bool endpoint = mode == "endpoint";
        float travel = endpoint ? radius : 2;
        var position = new Vector3(endpoint ? half : 0, 0, 0);
        var start = new Vector3(endpoint ? -2 * radius : -1, 0, z);
        using var world = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        var owner = world.AddStatic(new BoxShape(new(half, 1, half)), Pose.At(position));
        using var view = world.CreateQueryViewExcludingStatics([]);
        using var read = ((IPhysicsQueryLeaseSource)view).AcquireQueryReadLease();
        Assert.Same(world, read.SourceWorld);
        var probe = new CapsuleShape(radius, length);
        CapsuleSweepResult sweep = ((IPhysicsCapsuleSweep)view).SweepCapsuleCertified(
            probe, Pose.At(start), travel * Vector3.UnitX, QueryFilter.StaticsOnly);

        var contacts = new CapsuleContact[16];
        var witness = endpoint ? start + travel * Vector3.UnitX : position with { Z = z };
        var result = ((IPhysicsCapsuleContacts)view).QueryCapsuleContacts(
            probe, Pose.At(witness), 0.002f, contacts, QueryFilter.StaticsOnly);
        Assert.True(result.Complete);
        read.AssertCurrent();

        double outsideZ = Math.Max(0d, z - (double)half);
        double chordSquared = (double)radius * radius - outsideZ * outsideZ;
        if (mode == "clear")
        {
            Assert.True(chordSquared < 0);
            CertifiedGeneralSweepFixture.Clear(sweep, travel);
            Assert.Equal(0, result.Written);
            return;
        }

        Assert.True(chordSquared >= 0);
        double enter = position.X - (double)half - Math.Sqrt(chordSquared) - start.X;
        if (endpoint) Assert.Equal((double)travel, enter);
        CertifiedGeneralSweepFixture.HitContains(sweep, enter, enter);
        if (mode == "head-on")
            Assert.Contains(contacts.Take(result.Written), contact => contact.BodyHandle == owner.Value);
        else
        {
            Vector3 normal = endpoint ? -Vector3.UnitX : Vector3.UnitZ;
            double separation = endpoint ? 0 : outsideZ - radius;
            Assert.Contains(contacts.Take(result.Written), contact =>
                contact.BodyHandle == owner.Value && Vector3.Dot(contact.Normal, normal) > 0.99f &&
                Math.Abs(contact.Separation - separation) <= result.CertifiedErrorMetres);
        }
    }
}
