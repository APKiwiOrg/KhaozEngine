using System;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using KhaozEngine.Tests.Native;
using Xunit;
using static KhaozEngine.Tests.Physics.StaticMutationLeaseChecks;

namespace KhaozEngine.Tests.Physics;

    [Trait("Category", "PhysicsParity")]
public sealed class JoltStaticMutationLeaseTests
{
    [NativeFact]
    public void AcquisitionAlonePreservesBothGenerationsAndCapturesTheCompleteOwner()
    {
        using var world = Create();
        StaticMutationLeaseChecks.AcquisitionAlonePreservesBothGenerationsAndCapturesTheCompleteOwner(world);
    }

    [NativeTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void StaticEditsKeepTheirExactRevisionHooksInsideAndOutsideTheLease(bool leased)
    {
        using var world = Create();
        StaticMutationLeaseChecks.StaticEditsKeepTheirExactRevisionHooksInsideAndOutsideTheLease(world, leased,
            missingRemovalAdvancesGeneration: false);
    }

    [NativeFact]
    public void AnActiveReadRefusesAcquisitionBeforeEitherGenerationChanges()
    {
        using var world = Create();
        StaticMutationLeaseChecks.AnActiveReadRefusesAcquisitionBeforeEitherGenerationChanges(world, () => Read(world));
    }

    [NativeFact]
    public void NestedMutationAndExplicitReadLeasesAreRefusedWithoutShorteningTheWriter()
    {
        using var world = Create();
        StaticMutationLeaseChecks.NestedMutationAndExplicitReadLeasesAreRefusedWithoutShorteningTheWriter(world);
    }

    [NativeFact]
    public void ReadLeaseHoldsOutAWriterUntilRelease()
    {
        using var world = Create();
        StaticMutationLeaseChecks.ReadLeaseHoldsOutAWriterUntilRelease(world);
    }

    [NativeFact]
    public void ACompletedStaticEditHoldsReadersOutUntilMetadataPublication()
    {
        using var world = Create();
        StaticMutationLeaseChecks.ACompletedStaticEditHoldsReadersOutUntilMetadataPublication(world);
    }

    [NativeFact]
    public void WrongThreadCannotInspectOrReleaseTheWriter()
    {
        using var world = Create();
        StaticMutationLeaseChecks.WrongThreadCannotInspectOrReleaseTheWriter(world);
    }

    [NativeFact]
    public void ExpiredLeaseCannotCertifyOrReleaseAReplacementLease()
    {
        using var world = Create();
        StaticMutationLeaseChecks.ExpiredLeaseCannotCertifyOrReleaseAReplacementLease(world);
    }

    [NativeFact]
    public void AComposingFailureReleasesTheWriterWithoutRollingBackItsEdits()
    {
        using var world = Create();
        StaticMutationLeaseChecks.AComposingFailureReleasesTheWriterWithoutRollingBackItsEdits(world);
    }

    [NativeTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void InvalidatedWriterRefusesUseButDisposalStillReleasesTheGate(bool disposeOwner)
    {
        using var world = Create();
        StaticMutationLeaseChecks.InvalidatedWriterRefusesUseButDisposalStillReleasesTheGate(world, disposeOwner,
            releaseRejectsStaleWriter: false);
    }

    [NativeFact]
    public void FailedAcquisitionOnADisposedOwnerDoesNotLeakTheWriter()
    {
        using var world = Create();
        StaticMutationLeaseChecks.FailedAcquisitionOnADisposedOwnerDoesNotLeakTheWriter(world);
    }

    [NativeFact]
    public void BorrowedViewsRetainReadCapabilitiesWithoutExposingMutation()
    {
        using var world = Create();
        StaticMutationLeaseChecks.BorrowedViewsRetainReadCapabilitiesWithoutExposingMutation(world);
    }

    [NativeTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void StaticEditsInvalidateInstalledSupportAndCertifiedSweepEvidence(bool leased)
    {
        using var world = Create();
        StaticMutationLeaseChecks.StaticEditsInvalidateInstalledSupportAndCertifiedSweepEvidence(world, leased);
    }

    [NativeTheory]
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

    static JoltPhysicsWorld Create() => JoltPhysicsWorld.Create(JoltWorldOptions.Default with { Gravity = Vector3.Zero });

    sealed class UnrepresentableShape : PhysicsShape;
}
