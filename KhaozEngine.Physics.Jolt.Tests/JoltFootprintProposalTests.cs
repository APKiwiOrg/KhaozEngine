using System;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Physics.Jolt;

public sealed class JoltFootprintProposalTests
{
    [NativeFact]
    public void AProposalStartingInsideASelectedSurfaceIsInvalid()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        world.AddStatic(new BoxShape(new(0.5f)), Pose.Identity);
        using var lease = world.AcquireQueryReadLease();
        var proposal = new SupportFootprintProposal(new CapsuleShape(0.25f, 0.01f), Pose.At(new(0, 0.55f, 0)), 2);
        var request = new SupportFootprintRequest(Vector2.Zero, 0.25f, -1, 1, 0.8f, 0.0001f, proposal, proposal);
        var members = new SupportFootprintMember[SupportFootprintResult.MaximumElements];
        var joins = new ulong[members.Length * SupportFootprintResult.JoinWordsFor(members.Length)];
        var result = world.QuerySupportFootprint(lease, request, members, joins, QueryFilter.StaticsOnly);

        Assert.Equal(CapsuleFeatureStatus.Complete, result.Status);
        Assert.Equal(SupportProposalStatus.InvalidStart, result.AxisVerdict.Status);
        Assert.Equal(SupportProposalStatus.InvalidStart, result.FootVerdict.Status);
    }

    [NativeTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARepresentedNearMissDoesNotHideTheNextFootprintContact(bool includeLowerSurface)
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        world.AddStatic(new BoxShape(new(0.5f)), Pose.Identity);
        var lower = world.AddStatic(new BoxShape(new(0.5f, 0.125f, 0.5f)), Pose.At(new(1, -0.25f, 0)));
        using var view = world.CreateQueryViewExcludingStatics(includeLowerSurface ? [] : [lower]);
        using var lease = ((IPhysicsQueryLeaseSource)view).AcquireQueryReadLease();
        var axis = new Vector2(MathF.BitIncrement(0.75f), 0);
        var proposal = new SupportFootprintProposal(new CapsuleShape(0.25f, 0.01f), Pose.At(new(axis.X, 1.25f, 0)), 2);
        var request = new SupportFootprintRequest(axis, 0.25f, -1, 1, 0.8f, 0.0001f, proposal, proposal);
        var members = new SupportFootprintMember[SupportFootprintResult.MaximumElements];
        var joins = new ulong[members.Length * SupportFootprintResult.JoinWordsFor(members.Length)];
        var result = ((IPhysicsSupportFootprint)view).QuerySupportFootprint(lease, request, members, joins);

        Assert.Equal(CapsuleFeatureStatus.Complete, result.Status);
        var expected = includeLowerSurface ? SupportProposalStatus.Contact : SupportProposalStatus.Miss;
        Assert.Equal(expected, result.AxisVerdict.Status);
        Assert.Equal(expected, result.FootVerdict.Status);
        if (includeLowerSurface)
        {
            Assert.InRange(-0.125, result.FootVerdict.LowestLower, result.FootVerdict.LowestUpper);
            Assert.Contains(members[..result.Members], member => member.Static == lower && member.ProposalMask == 3);
        }
    }
}
