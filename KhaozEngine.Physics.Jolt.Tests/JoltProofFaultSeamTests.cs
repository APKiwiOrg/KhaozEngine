using System;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Physics.Jolt;

public sealed class JoltProofFaultSeamTests
{
    [Fact, Trait("Category", "Native")]
    public void BoundedCompoundSweepDiscardsAnEarlierChildHit()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        var box = new BoxShape(new(0.5f));
        world.AddStatic(new CompoundShape([new(box, Pose.Identity), new(box, Pose.At(new(3, 0, 0)))]), Pose.Identity);
        using var view = (JoltQueryView)world.CreateQueryViewExcludingStatics([]);
        var capsule = new CapsuleQueryDimensions(0.25f, 0);
        Assert.Equal(CapsuleSweepStatus.Hit, view.SweepCapsuleCertified(capsule, Pose.Identity, new(4, 0, 0)).Status);
        var single = world.SweepWithBudgetForTests(view, capsule, Pose.Identity, Vector3.UnitX,
            QueryFilter.StaticsOnly, 1, out var first);
        Assert.Equal(CapsuleSweepStatus.Hit, single.Status);
        Assert.Equal(0, single.ImpactDistance);

        var refused = world.SweepWithBudgetForTests(view, capsule, Pose.Identity, new(4, 0, 0),
            QueryFilter.StaticsOnly, 1, out var all);

        Assert.Equal(default, refused);
        Assert.Equal(1, first.Descendants);
        Assert.False(first.Exhausted);
        Assert.Equal(1, all.Descendants);
        Assert.True(all.Exhausted);
    }

    [Fact, Trait("Category", "Native")]
    public void ReplacedPlacementRebuildsTheWarmFormUnderTheSameGeneration()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        var owner = world.AddStatic(new BoxShape(new(1, 0.5f, 1)), Pose.At(new(0, -0.5f, 0)));
        var members = new SupportFootprintMember[256];
        var joins = new ulong[1024];
        var request = JoltFootprintSeamTests.Request(0, 0);
        long beforeGeneration;
        using (var lease = world.AcquireQueryReadLease())
        {
            beforeGeneration = lease.GeometryGeneration;
            var before = world.QuerySupportFootprint(lease, request, members, joins);
            Assert.Equal(CapsuleFeatureStatus.Complete, before.Status);
            Assert.Equal(SupportProposalStatus.Contact, before.FootVerdict.Status);
            Assert.InRange(0, before.FootVerdict.LowestLower, before.FootVerdict.LowestUpper);
        }
        var original = Assert.Single(world.CopyLiveLeafBounds());
        Assert.True(world.ReplaceProofPlacementForTests(owner, 0, Pose.At(new(0, -0.75f, 0)),
            new(new(-2, -2, -2), new(2, 0, 2))));

        using var current = world.AcquireQueryReadLease();
        var updated = world.QuerySupportFootprint(current, request, members, joins);
        Assert.Equal(CapsuleFeatureStatus.Complete, updated.Status);
        Assert.Equal(SupportProposalStatus.Contact, updated.FootVerdict.Status);
        Assert.InRange(-0.25, updated.FootVerdict.LowestLower, updated.FootVerdict.LowestUpper);
        Assert.True(updated.FootVerdict.LowestUpper < 0);
        Assert.Equal(beforeGeneration, current.GeometryGeneration);
        var live = Assert.Single(world.CopyLiveLeafBounds());
        Assert.Equal(original.shape, live.shape);
        Assert.Equal(original.generation, live.generation);
    }

    [Fact, Trait("Category", "Native")]
    public void MissedPublicationStaysUnavailableAfterUnrelatedRegistration()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        var box = new BoxShape(new(0.5f));
        world.AddStatic(box, Pose.Identity);
        var capsule = new CapsuleQueryDimensions(0.25f, 0);
        Assert.Equal(CapsuleSweepStatus.Hit, Read().Status);

        world.AdvanceUnhandledGenerationForTests();
        Assert.Equal(default, Read());
        var registration = world.AddStatic(box, Pose.At(new(12, 0, 0)));
        Assert.True(registration.Value > 0);
        Assert.Equal(default, Read());

        CapsuleSweepResult Read() => world.SweepCapsuleCertified(capsule, Pose.At(new(-2, 0, 0)), new(4, 0, 0));
    }

    [Fact, Trait("Category", "Native")]
    public void MeshCountUsesTheAuthenticatedSelectedLeafAndNativeToken()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        var mesh = world.AddStatic(new TriangleMeshShape(
            [Vector3.Zero, Vector3.UnitX, Vector3.UnitZ, Vector3.UnitX + Vector3.UnitZ], [0, 1, 2, 1, 3, 2]),
            Pose.Identity);
        var native = Assert.Single(world.CopyLiveLeafBounds());
        using var selected = (JoltQueryView)world.CreateQueryViewExcludingStatics([]);
        using var excluded = (JoltQueryView)world.CreateQueryViewExcludingStatics([mesh]);
        using var lease = selected.AcquireQueryReadLease();

        var represented = world.ReadRepresentedMeshCountForTests(lease, mesh, selected);

        Assert.Equal(new JoltRepresentedMeshCount(native.shape, 2), represented);
        var result = selected.QueryCapsuleFeature(lease, mesh, new CapsuleShape(0.25f, 0.5f),
            Pose.At(new(0.25f, 0.5078125f, 0.25f)), 0.01f, []);
        Assert.Equal(CapsuleFeatureStatus.CapacityExceeded, result.Status);
        Assert.Equal(represented, world.ReadRepresentedMeshCountForTests(lease, mesh, selected));
        Assert.Throws<ArgumentException>(() => world.ReadRepresentedMeshCountForTests(lease, mesh, excluded));
        lease.Dispose();
        using var hidden = excluded.AcquireQueryReadLease();
        Assert.Null(world.ReadRepresentedMeshCountForTests(hidden, mesh, excluded));
    }
}
