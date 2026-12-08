using System;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using KhaozEngine.Tests.Native;
using Xunit;
using static KhaozEngine.Tests.Physics.StaticMutationLeaseChecks;

namespace KhaozEngine.Tests.Physics;

[Trait("Category", "NativePhysics")]
public sealed class JoltStaticMutationLeaseTests
{
    [Fact, Trait("Category", "Native")]
    public void AcquisitionAlonePreservesBothGenerationsAndCapturesTheCompleteOwner()
    {
        using var world = Create();
        StaticMutationLeaseChecks.AcquisitionAlonePreservesBothGenerationsAndCapturesTheCompleteOwner(world);
    }

    [Theory, Trait("Category", "Native")]
    [InlineData(false)]
    [InlineData(true)]
    public void StaticEditsKeepTheirExactRevisionHooksInsideAndOutsideTheLease(bool leased)
    {
        using var world = Create();
        StaticMutationLeaseChecks.StaticEditsKeepTheirExactRevisionHooksInsideAndOutsideTheLease(world, leased,
            missingRemovalAdvancesGeneration: false);
    }

    [Theory, Trait("Category", "Native")]
    [InlineData(false)]
    [InlineData(true)]
    public void AnActiveReadRefusesAcquisitionBeforeEitherGenerationChanges(bool explicitLease)
    {
        using var world = Create();
        StaticMutationLeaseChecks.AnActiveReadRefusesAcquisitionBeforeEitherGenerationChanges(world,
            () => explicitLease ? Read(world) : world.EnterQuery());
    }

    [Fact, Trait("Category", "Native")]
    public void NestedMutationAndExplicitReadLeasesAreRefusedWithoutShorteningTheWriter()
    {
        using var world = Create();
        StaticMutationLeaseChecks.NestedMutationAndExplicitReadLeasesAreRefusedWithoutShorteningTheWriter(world);
    }

    [Fact, Trait("Category", "Native")]
    public void ReadLeaseHoldsOutAWriterUntilRelease()
    {
        using var world = Create();
        StaticMutationLeaseChecks.ReadLeaseHoldsOutAWriterUntilRelease(world);
    }

    [Fact, Trait("Category", "Native")]
    public void ACompletedStaticEditHoldsReadersOutUntilMetadataPublication()
    {
        using var world = Create();
        StaticMutationLeaseChecks.ACompletedStaticEditHoldsReadersOutUntilMetadataPublication(world);
    }

    [Fact, Trait("Category", "Native")]
    public void WrongThreadCannotInspectOrReleaseTheWriter()
    {
        using var world = Create();
        StaticMutationLeaseChecks.WrongThreadCannotInspectOrReleaseTheWriter(world);
    }

    [Fact, Trait("Category", "Native")]
    public void ExpiredLeaseCannotCertifyOrReleaseAReplacementLease()
    {
        using var world = Create();
        StaticMutationLeaseChecks.ExpiredLeaseCannotCertifyOrReleaseAReplacementLease(world);
    }

    [Fact, Trait("Category", "Native")]
    public void AComposingFailureReleasesTheWriterWithoutRollingBackItsEdits()
    {
        using var world = Create();
        StaticMutationLeaseChecks.AComposingFailureReleasesTheWriterWithoutRollingBackItsEdits(world);
    }

    [Theory, Trait("Category", "Native")]
    [InlineData(false)]
    [InlineData(true)]
    public void InvalidatedWriterRefusesUseButDisposalStillReleasesTheGate(bool disposeOwner)
    {
        using var world = Create();
        StaticMutationLeaseChecks.InvalidatedWriterRefusesUseButDisposalStillReleasesTheGate(world, disposeOwner,
            releaseRejectsStaleWriter: false);
    }

    [Fact, Trait("Category", "Native")]
    public void FailedAcquisitionOnADisposedOwnerDoesNotLeakTheWriter()
    {
        using var world = Create();
        StaticMutationLeaseChecks.FailedAcquisitionOnADisposedOwnerDoesNotLeakTheWriter(world);
    }

    [Fact, Trait("Category", "Native")]
    public void BorrowedViewsRetainReadCapabilitiesWithoutExposingMutation()
    {
        using var world = Create();
        StaticMutationLeaseChecks.BorrowedViewsRetainReadCapabilitiesWithoutExposingMutation(world);
    }

    [Theory, Trait("Category", "Native")]
    [InlineData(false)]
    [InlineData(true)]
    public void StaticEditsInvalidateInstalledSupportAndCertifiedSweepEvidence(bool leased)
    {
        using var world = Create();
        StaticMutationLeaseChecks.StaticEditsInvalidateInstalledSupportAndCertifiedSweepEvidence(world, leased);
    }

    [Theory, Trait("Category", "Native")]
    [InlineData(false)]
    [InlineData(true)]
    public void UnrepresentableStaticLeavesEvidenceCurrentAndReleasesItsWriter(bool leased)
    {
        using var world = Create();
        Assert.Equal(CapsuleSweepStatus.Clear, Sweep(world).Status);
        long geometry = ReadGeneration(world), statics = StaticRevision(world);

        Assert.Throws<NotSupportedException>(() =>
        {
            using IPhysicsStaticMutationLease? writer = leased ? Acquire(world) : null;
            world.AddStatic(new UnrepresentableShape(), Pose.Identity);
        });

        Assert.Equal(geometry, ReadGeneration(world));
        Assert.Equal(statics, StaticRevision(world));
        Assert.Equal(CapsuleSweepStatus.Clear, Sweep(world).Status);
        LeaseTestThread.Start(() => world.AddStatic(new BoxShape(new(0.5f)), Pose.At(new(2, 2, 0)))).Join();
        Assert.Equal(CapsuleSweepStatus.Hit, Sweep(world).Status);
    }

    [Theory, Trait("Category", "Native")]
    [InlineData(false)]
    [InlineData(true)]
    public void RejectedNativeInstallationPreservesEvidenceAndReleasesItsWriter(bool leased)
    {
        using var world = Create();
        StaticHandle first = world.AddStatic(new BoxShape(new(0.5f)), Pose.At(new(2, 2, 0)));
        var before = Sweep(world);
        Assert.Equal(CapsuleSweepStatus.Hit, before.Status);
        long generation = ReadGeneration(world);
        long revision = StaticRevision(world);
        var evidence = Assert.Single(world.CopyLiveLeafBounds());
        Assert.Equal((ulong)first.Value, evidence.logical_id);
        var rejectedMesh = new TriangleMeshShape(
            [Vector3.Zero, new Vector3(16384, 0, 0), new Vector3(0.00390625f, 0, 4)], [0, 1, 2]);

        using (IPhysicsStaticMutationLease? writer = leased ? Acquire(world) : null)
        {
            var refusal = Assert.Throws<PhysicsWorldException>(() => world.AddStatic(rejectedMesh, Pose.Identity));
            Assert.Equal(PhysicsWorldFailureReason.ShapeGeometryAuditFailed, refusal.Reason);
            Assert.Equal(0u, refusal.OperationIndex);
            Assert.Equal((ulong)(first.Value + 1), refusal.LogicalId);
            writer?.AssertCurrent();
            Assert.Equal(revision, StaticRevision(world));
            Assert.Equal(evidence, Assert.Single(world.CopyLiveLeafBounds()));
        }

        Assert.Equal(generation, ReadGeneration(world));
        var after = Sweep(world);
        Assert.Equal(before.Status, after.Status);
        Assert.Equal(before.ImpactDistance, after.ImpactDistance);
        using (var next = Acquire(world))
        {
            var replacement = world.AddStatic(new BoxShape(new(0.5f)), Pose.At(new(0, -3, 0)));
            Assert.NotEqual(first, replacement);
            next.AssertCurrent();
            Assert.Equal(revision + 1, StaticRevision(world));
        }
        Assert.Equal(generation + 1, ReadGeneration(world));
        var recovered = Sweep(world);
        Assert.Equal(before.Status, recovered.Status);
        Assert.Equal(before.ImpactDistance, recovered.ImpactDistance);
    }

    static JoltPhysicsWorld Create() => JoltPhysicsWorld.Create(JoltWorldOptions.Default with { Gravity = Vector3.Zero });

    sealed class UnrepresentableShape : PhysicsShape;
}
