using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Geometry;
using KhaozEngine.Physics.Jolt;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Physics.Jolt;

[Collection("AllocSensitive")]
public sealed class JoltFootprintLifetimeTests
{
    [Fact, Trait("Category", "Native")]
    public void QueryInAnotherWorldDoesNotRetainDisposedWorldEvidence()
    {
        WeakReference address = CaptureDisposedWorldAddress();
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        world.AddStatic(new BoxShape(new(0.5f)), Pose.At(new(0, -0.5f, 0)));
        bool? retained = null;

        var prior = ContactAllocationDiagnostics.Exchange((phase, begin) =>
        {
            if (begin && phase == ContactAllocationPhase.SupportColumnSetup)
            {
                GC.Collect();
                retained = address.IsAlive;
            }
        });
        try { Assert.Equal(CapsuleFeatureStatus.Complete, Query(world).Status); }
        finally { ContactAllocationDiagnostics.SetObserver(prior); }

        Assert.Equal(false, retained);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference CaptureDisposedWorldAddress()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        world.AddStatic(new ConvexHullShape([
            new(-.5f, -.5f, -.5f), new(-.5f, -.5f, .5f), new(.5f, -.5f, -.5f), new(.5f, -.5f, .5f),
            new(-.5f, .5f, -.5f), new(-.5f, .5f, .5f), new(.5f, .5f, -.5f), new(.5f, .5f, .5f),
        ]), Pose.At(new(0, -0.5f, 0)));
        WeakReference? address = null;
        var prior = PhysicsCandidateIndex.ExchangeAudit((leaves, _, _, _) =>
        {
            var hull = Assert.Single(leaves.ToArray());
            address ??= new WeakReference(Assert.IsType<AuthoredHullAddresses>(hull.HullAddresses));
        });
        try { Assert.Equal(CapsuleFeatureStatus.Complete, Query(world).Status); }
        finally { PhysicsCandidateIndex.ExchangeAudit(prior); }
        return Assert.IsType<WeakReference>(address);
    }

    private static SupportFootprintResult Query(JoltPhysicsWorld world)
    {
        using var lease = world.AcquireQueryReadLease();
        var proposal = new SupportFootprintProposal(new CapsuleShape(.25f, .01f), Pose.At(new(0, .9f, 0)), 2);
        var request = new SupportFootprintRequest(Vector2.Zero, .25f, -1, 1, .8f, .0001f, proposal, proposal);
        var members = new SupportFootprintMember[SupportFootprintResult.MaximumElements];
        var joins = new ulong[members.Length * SupportFootprintResult.JoinWordsFor(members.Length)];
        return world.QuerySupportFootprint(lease, request, members, joins, QueryFilter.StaticsOnly);
    }
}
