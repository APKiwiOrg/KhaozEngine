using System;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Physics.Jolt;

[CollectionDefinition("AllocSensitive", DisableParallelization = true)]
public sealed class AllocSensitiveCollection;

[Collection("AllocSensitive")]
public sealed class JoltDependentQueryAllocationTests
{
    [NativeTheory]
    [Trait("Issue", "2031")]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void WarmContactEvidenceDoesNotAllocate(bool mesh, bool moving)
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        PhysicsShape floor = mesh
            ? new TriangleMeshShape([new(-2, 0, -2), new(0, 0, 2), new(2, 0, -2)], [0, 2, 1])
            : new BoxShape(new(1, 0.5f, 1));
        int body;
        DynamicBodyHandle kinematic = default;
        if (moving)
        {
            kinematic = world.AddDynamic(floor, Pose.Identity, new DynamicBodyDescription(0) { LinearVelocity = Vector3.UnitY });
            body = kinematic.Value;
        }
        else body = world.AddStatic(floor, Pose.At(mesh ? Vector3.Zero : new(0, -0.5f, 0))).Value;
        QueryFilter filter = moving ? QueryFilter.DynamicsOnly : QueryFilter.StaticsOnly;
        var probe = new CapsuleShape(0.25f, 0.5f);
        var pose = Pose.At(new(0, 0.5078125f, 0));
        var contacts = new CapsuleContact[8];
        CapsuleContactResult result = default;

        ReadContacts();
        AssertContact(0);
        float height = 0;
        if (moving)
        {
            world.Step(0.0625f);
            height = world.GetDynamicPose(kinematic).Position.Y;
            Assert.True(height > 0);
        }
        using (world.AcquireQueryReadLease())
            AllocationMeasurement.NoPerCallAllocation(nameof(WarmContactEvidenceDoesNotAllocate), ReadContacts);
        AssertContact(height);

        void ReadContacts() =>
            result = world.QueryCapsuleContacts(probe, pose, 0.01f, contacts, filter);

        void AssertContact(float height)
        {
            Assert.True(result.Complete);
            var contact = Assert.Single(contacts[..result.Written], contact => contact.BodyHandle == body);
            float separation = pose.Position.Y - probe.Length * 0.5f - probe.Radius - height;
            Assert.InRange(MathF.Abs(separation - contact.Separation), 0, result.CertifiedErrorMetres);
        }
    }

    [NativeTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void WarmPublicationAndDependentQueriesDoNotAllocate(bool movingBody)
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default with { WorkerMode = JoltWorkerMode.Pool });
        var floor = world.AddStatic(new BoxShape(new(1, 0.5f, 1)), Pose.At(new(0, -0.5f, 0)));
        if (movingBody)
            world.AddDynamic(new BoxShape(new(0.25f)), Pose.At(new(3, 2, 0)),
                new DynamicBodyDescription(1) { LinearVelocity = -Vector3.UnitY });

        var probe = new CapsuleShape(0.25f, 0.01f);
        var proposal = new SupportFootprintProposal(probe, Pose.At(new(0, 0.9f, 0)), 2);
        var request = new SupportFootprintRequest(Vector2.Zero, 0.25f, -1, 1, 0.8f, 0.0001f, proposal, proposal);
        var members = new SupportFootprintMember[SupportFootprintResult.MaximumElements];
        var joins = new ulong[members.Length * SupportFootprintResult.JoinWordsFor(members.Length)];
        var leases = (IPhysicsTransientQueryLeaseSource)world;
        RayHit ray = default;
        SweepHit sweep = default;
        SupportFootprintResult footprint = default;
        bool hitRay = false, hitSweep = false;

        ReadTick();
        AssertComplete();
        using var capture = new SupportCaptureCounter();
        AllocationMeasurement.NoPerCallAllocation(nameof(WarmPublicationAndDependentQueriesDoNotAllocate), ReadTick);
        AssertComplete();
        Assert.Equal(2ul, world.CompletedTick);
        Assert.Equal(0, capture.Count);

        void ReadTick()
        {
            world.Step(1f / 60);
            using var borrowed = leases.AcquireTransientQueryLease();
            hitRay = world.Raycast(Vector3.UnitY, -Vector3.UnitY, 2, out ray, QueryFilter.StaticsOnly);
            hitSweep = world.SweepCapsule(probe, Pose.At(Vector3.UnitY), -Vector3.UnitY, 2, out sweep, QueryFilter.StaticsOnly);
            footprint = new PhysicsFootprintRead(null, borrowed).QueryFootprint(world, request, members, joins).Result;
        }

        void AssertComplete()
        {
            Assert.True(hitRay);
            Assert.Equal(floor, ray.Body);
            Assert.True(hitSweep);
            Assert.Equal(floor, sweep.Body);
            Assert.Equal(CapsuleFeatureStatus.Complete, footprint.Status);
            Assert.True(footprint.Witnesses > 0);
        }
    }

    [NativeFact]
    public void InstalledFootprintFormsFollowRemovalAndRebase()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        var floor = new BoxShape(new(1, 0.5f, 1));
        var removed = world.AddStatic(floor, Pose.At(new(0, -0.5f, 0)));
        world.Step(1f / 60);
        using (var initial = world.AcquireQueryReadLease())
            Assert.Equal(removed, QueryAt(world, initial, Vector3.Zero, Vector3.Zero));

        world.RemoveStatic(removed);
        var installed = world.AddStatic(floor, Pose.At(new(1, -0.5f, 0)));
        world.Step(1f / 60);
        var origin = new Vector3(8, 4, -8);
        world.Rebase(origin);
        using var lease = world.AcquireQueryReadLease();
        Assert.Equal(installed, QueryAt(world, lease, Vector3.UnitX, origin));
    }

    private static StaticHandle QueryAt(JoltPhysicsWorld world, IPhysicsQueryLease lease, Vector3 centre, Vector3 origin)
    {
        var probe = new CapsuleShape(0.25f, 0.01f);
        var proposal = new SupportFootprintProposal(probe, Pose.At(centre + new Vector3(0, 0.9f, 0) - origin), 2);
        var request = new SupportFootprintRequest(new Vector2(centre.X - origin.X, centre.Z - origin.Z), 0.25f,
            -1 - origin.Y, 1 - origin.Y, 0.8f, 0.0001f, proposal, proposal);
        var members = new SupportFootprintMember[SupportFootprintResult.MaximumElements];
        var joins = new ulong[members.Length * SupportFootprintResult.JoinWordsFor(members.Length)];
        var hit = world.QuerySupportFootprint(lease, request, members, joins, QueryFilter.StaticsOnly);
        Assert.Equal(CapsuleFeatureStatus.Complete, hit.Status);
        Assert.True(hit.Witnesses > 0);
        var member = Assert.Single(members[..hit.Members], row =>
            row.HasDiscMaximum && row.UpwardLower >= request.CosMaxSlope);
        Assert.InRange(-origin.Y, member.DiscHeightLower, member.DiscHeightUpper);

        var referenceMembers = new SupportFootprintMember[members.Length];
        var referenceJoins = new ulong[joins.Length];
        using var reference = SupportReferenceEvaluation.Begin();
        var referenceHit = world.QuerySupportFootprint(lease, request, referenceMembers, referenceJoins,
            QueryFilter.StaticsOnly);
        Assert.Equal(hit, referenceHit);
        Assert.Equal(members[..hit.Members], referenceMembers[..referenceHit.Members]);
        Assert.Equal(joins[..(hit.Members * hit.JoinWordsPerRow)],
            referenceJoins[..(referenceHit.Members * referenceHit.JoinWordsPerRow)]);
        return member.Static;
    }

    private sealed class SupportCaptureCounter : IDisposable
    {
        private readonly Action<ContactAllocationPhase, bool>? _prior;

        internal int Count;

        internal SupportCaptureCounter() => _prior = ContactAllocationDiagnostics.Exchange(Observe);

        private void Observe(ContactAllocationPhase phase, bool begin)
        {
            if (begin && phase == ContactAllocationPhase.RepresentedSupportCapture)
                Count++;
        }

        public void Dispose() => ContactAllocationDiagnostics.SetObserver(_prior);
    }

}
