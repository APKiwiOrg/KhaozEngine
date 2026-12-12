using System;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Physics.Jolt;

[Collection("AllocSensitive")]
[Trait("Issue", "2086")]
public sealed class JoltNestedLoanAllocationTests
{
    [Theory, Trait("Category", "Native")]
    [InlineData("sweep")]
    [InlineData("contact")]
    [InlineData("footprint")]
    public void WarmNestedReadsRetainBothDepths(string query)
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        world.AddStatic(new BoxShape(new(0.5f)), new(Vector3.Zero, new Quaternion(0, 0, 1, 0)));
        using var lease = world.AcquireQueryReadLease();
        var capsule = new CapsuleShape(0.25f, 0.5f);
        var probe = Pose.At(new(0, 1.0078125f, 0));
        var proposal = new SupportFootprintProposal(capsule, Pose.At(new(0, 2, 0)), 3);
        var request = new SupportFootprintRequest(Vector2.Zero, 0.25f, -1, 1, 0.8f, 0.0001f, proposal, proposal);
        var members = new[] { new SupportFootprintMember[16], new SupportFootprintMember[16] };
        var joins = new[] { new ulong[16], new ulong[16] };
        var contacts = new[] { new CapsuleContact[16], new CapsuleContact[16] };
        int depth = 0;
        int[] results = new int[2];
        Action read = query switch { "sweep" => Sweep, "contact" => Contacts, _ => Footprint };

        if (query == "sweep")
            world.ObserveSweepScratchForTests = (_, entering) => Nest(entering);
        var prior = ContactAllocationDiagnostics.Exchange(query == "sweep" ? null : (phase, entering) =>
        {
            if (phase == (query == "contact" ? ContactAllocationPhase.SupportContacts : ContactAllocationPhase.SupportColumnSetup))
                Nest(entering);
        });
        try
        {
            read();
            Assert.True(results[0] > 0);
            Assert.Equal(results[0], results[1]);
            int prime = results[0];
            Array.Clear(results);

            AllocationMeasurement.NoPerCallAllocation($"Nested {query}", read);

            Assert.Equal(prime, results[0]);
            Assert.Equal(prime, results[1]);
        }
        finally { ContactAllocationDiagnostics.Exchange(prior); }

        void Nest(bool entering)
        {
            if (!entering || depth != 0) return;
            depth = 1;
            read();
            depth = 0;
        }

        void Sweep() => results[depth] = world.SweepCapsuleCertified(capsule, Pose.At(new(0, 2, 0)),
            new(0, -2, 0), QueryFilter.StaticsOnly).Status == CapsuleSweepStatus.Hit ? 1 : 0;

        void Contacts()
        {
            var result = world.QueryCapsuleContacts(capsule, probe, .01f, contacts[depth], QueryFilter.StaticsOnly);
            results[depth] = result.Complete ? result.Written : 0;
        }

        void Footprint()
        {
            var result = world.QuerySupportFootprint(lease, request, members[depth], joins[depth], QueryFilter.StaticsOnly);
            results[depth] = result.Status == CapsuleFeatureStatus.Complete ? result.Members : 0;
        }
    }
}
