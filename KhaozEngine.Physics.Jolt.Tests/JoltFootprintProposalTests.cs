using System;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Physics.Jolt;

public sealed class JoltFootprintProposalTests
{
    [Fact, Trait("Category", "Native")]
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

    [Theory, Trait("Category", "Native")]
    [InlineData(0.01f, 0f, false, true)]
    [InlineData(2f, 8f, false, true)]
    [InlineData(0.005f, 1f, false, false)]
    [InlineData(2.01f, 1f, false, false)]
    [InlineData(0.25f, -0.01f, false, false)]
    [InlineData(0.25f, 8.01f, false, false)]
    [InlineData(0.25f, 1f, true, false)]
    public void FootprintProposalAdmissionEnforcesTheDomainBeforeCandidateWork(
        float radius, float length, bool rotateFootProposal, bool admitted)
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        world.AddStatic(new BoxShape(new(0.5f)), Pose.At(new(20, 0, 0)));
        using var lease = world.AcquireQueryReadLease();
        var start = Pose.At(new(0, 6, 0));
        var legal = new SupportFootprintProposal(new CapsuleShape(0.25f, 1), start, 2);
        var axis = rotateFootProposal ? legal : legal with { Probe = new CapsuleShape(radius, length) };
        var foot = rotateFootProposal ? legal with { Start = new Pose(start.Position, new Quaternion(0, 1, 0, 0)) } : legal;
        var request = new SupportFootprintRequest(Vector2.Zero, 0.25f, -1, 1, 0.8f, 0.0001f, axis, foot);

        var prior = SupportQueryDiagnostics.Exchange(SupportQueryDiagnostics.ThreadState.Fresh(true));
        try
        {
            var result = world.QuerySupportFootprint(lease, request, [], [], QueryFilter.StaticsOnly);

            Assert.Equal(admitted ? CapsuleFeatureStatus.Complete : CapsuleFeatureStatus.Unsupported, result.Status);
            Assert.Equal(admitted ? 1 : 0, SupportQueryDiagnostics.Snapshot().Volumes);
        }
        finally
        {
            SupportQueryDiagnostics.Exchange(prior);
        }
    }

    [Theory, Trait("Category", "Native")]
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
