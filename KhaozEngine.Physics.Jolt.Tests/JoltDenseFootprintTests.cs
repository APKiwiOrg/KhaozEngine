using System;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Physics.Jolt;

public sealed class JoltDenseFootprintTests
{
    [NativeFact]
    public void CapacityRefusalReleasesDenseProposalPolygons()
    {
        var options = JoltWorldOptions.Default;
        using var world = JoltPhysicsWorld.Create(options);
        var box = new BoxShape(new(1, .5f, 1));
        for (int i = 0; i < options.BodyCapacity; i++)
            world.AddStatic(box, Pose.At(new(0, -.5f, 0)));

        using var lease = world.AcquireQueryReadLease();
        var capsule = new CapsuleShape(.25f, .01f);
        var proposal = new SupportFootprintProposal(capsule, Pose.At(new(0, .9f, 0)), 2);
        var request = new SupportFootprintRequest(Vector2.Zero, .25f, -1, 1, .8f, .0001f, proposal, proposal);
        var sentinel = default(SupportFootprintMember) with { ElementId = -1 };
        var members = new SupportFootprintMember[SupportFootprintResult.MaximumElements];
        var joins = new ulong[members.Length * SupportFootprintResult.JoinWordsFor(members.Length)];
        Array.Fill(members, sentinel);
        Array.Fill(joins, ulong.MaxValue);
        using var measure = new JoltSupportWorkScope();

        int proposalHeights = 0;
        bool reconstructing = false;
        var prior = ContactAllocationDiagnostics.Exchange(null);
        ContactAllocationDiagnostics.SetObserver((phase, entering) =>
        {
            if (phase == ContactAllocationPhase.RepresentedProposalWalk) reconstructing = entering;
            if (entering && reconstructing && phase == ContactAllocationPhase.RepresentedProposalHeight)
                proposalHeights++;
            prior?.Invoke(phase, entering);
        });
        SupportFootprintResult result;
        try { result = world.QuerySupportFootprint(lease, request, members, joins, QueryFilter.StaticsOnly); }
        finally { ContactAllocationDiagnostics.SetObserver(prior); }

        Assert.Equal(CapsuleFeatureStatus.CapacityExceeded, result.Status);
        Assert.Equal(members.Length + 1, result.RequiredElements);
        Assert.All(members, member => Assert.Equal(sentinel, member));
        Assert.All(joins, word => Assert.Equal(ulong.MaxValue, word));
        Assert.Equal(1, measure.Work.ProposalWalks);
        Assert.Equal(12 * (int)options.BodyCapacity, proposalHeights);
        Assert.InRange(world.RetainedFootprintPolygons, 1, members.Length);
        Assert.InRange(world.LastFootprintPolygonPeak, members.Length, members.Length + 6);
    }
}
