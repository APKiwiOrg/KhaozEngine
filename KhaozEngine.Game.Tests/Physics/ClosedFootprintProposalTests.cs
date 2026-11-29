using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Physics;
using Xunit;

namespace KhaozEngine.Tests.Physics;

public sealed class ClosedFootprintProposalTests
{
    public static IEnumerable<object[]> Endpoints()
    {
        foreach (object[] backend in PhysicsSpikeWorlds.Backends())
        {
            yield return [0.75f, backend[0]];
            yield return [2.75f, backend[0]];
        }
    }

    [Theory]
    [MemberData(nameof(Endpoints))]
    public void ADownwardProposalIncludesBothExactEndpoints(float startY, bool candidate)
    {
        using var world = PhysicsSpikeWorlds.Create(candidate);
        StaticHandle floor = world.AddStatic(new BoxShape(new(0.5f)), Pose.Identity);
        using var view = world.CreateQueryViewExcludingStatics([]);
        using var lease = ((IPhysicsQueryLeaseSource)view).AcquireQueryReadLease();
        var proposal = new SupportFootprintProposal(new CapsuleShape(0.25f, 0), Pose.At(new(0, startY, 0)), 2);
        var request = new SupportFootprintRequest(Vector2.Zero, 0.25f, 0.49, 0.51, 0.8f, 0.0001f, proposal, proposal);
        var members = new SupportFootprintMember[16];
        var joins = new ulong[16];
        var result = ((IPhysicsSupportFootprint)view).QuerySupportFootprint(lease, request, members, joins,
            QueryFilter.StaticsOnly);
        Assert.Equal(CapsuleFeatureStatus.Complete, result.Status);
        Assert.Equal(SupportProposalStatus.Contact, result.AxisVerdict.Status);
        Assert.Equal(SupportProposalStatus.Contact, result.FootVerdict.Status);
        Assert.InRange(0.5, result.AxisVerdict.LowestLower, result.AxisVerdict.LowestUpper);
        Assert.InRange(0.5, result.FootVerdict.LowestLower, result.FootVerdict.LowestUpper);
        Assert.Contains(members[..result.Members], member => member.Static == floor && member.ProposalMask == 3);
    }
}
