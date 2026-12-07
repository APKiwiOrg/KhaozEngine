using System;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Bepu;
using Xunit;

namespace KhaozEngine.Tests.Physics;

public sealed partial class StaticMutationLeaseTests
{
    static readonly BoxShape Box = new(new Vector3(0.5f));

    [Fact]
    public void AcquisitionAlonePreservesBothGenerationsAndCapturesTheCompleteOwner()
    {
        using var world = new BepuPhysicsWorld(Vector3.Zero);
        StaticMutationLeaseChecks.AcquisitionAlonePreservesBothGenerationsAndCapturesTheCompleteOwner(world);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StaticEditsKeepTheirExactRevisionHooksInsideAndOutsideTheLease(bool leased)
    {
        using var world = new BepuPhysicsWorld(Vector3.Zero);
        StaticMutationLeaseChecks.StaticEditsKeepTheirExactRevisionHooksInsideAndOutsideTheLease(world, leased,
            missingRemovalAdvancesGeneration: true);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnActiveReadRefusesAcquisitionBeforeEitherGenerationChanges(bool explicitLease)
    {
        using var world = new BepuPhysicsWorld(Vector3.Zero);
        StaticMutationLeaseChecks.AnActiveReadRefusesAcquisitionBeforeEitherGenerationChanges(world,
            explicitLease ? () => world.AcquireQueryReadLease() : () => world.EnterQueryForTests());
    }

    [Fact]
    public void NestedMutationAndExplicitReadLeasesAreRefusedWithoutShorteningTheWriter()
    {
        using var world = new BepuPhysicsWorld(Vector3.Zero);
        StaticMutationLeaseChecks.NestedMutationAndExplicitReadLeasesAreRefusedWithoutShorteningTheWriter(world);
    }

    [Fact]
    public void ReadLeaseHoldsOutAWriterUntilRelease()
    {
        using var world = new BepuPhysicsWorld(Vector3.Zero);
        StaticMutationLeaseChecks.ReadLeaseHoldsOutAWriterUntilRelease(world);
    }

    [Fact]
    public void ACompletedStaticEditHoldsReadersOutUntilMetadataPublication()
    {
        using var world = new BepuPhysicsWorld(Vector3.Zero);
        StaticMutationLeaseChecks.ACompletedStaticEditHoldsReadersOutUntilMetadataPublication(world);
    }

    [Fact]
    public void WrongThreadCannotInspectOrReleaseTheWriter()
    {
        using var world = new BepuPhysicsWorld(Vector3.Zero);
        StaticMutationLeaseChecks.WrongThreadCannotInspectOrReleaseTheWriter(world);
    }

    [Fact]
    public void ExpiredLeaseCannotCertifyOrReleaseAReplacementLease()
    {
        using var world = new BepuPhysicsWorld(Vector3.Zero);
        StaticMutationLeaseChecks.ExpiredLeaseCannotCertifyOrReleaseAReplacementLease(world);
    }

    [Fact]
    public void AComposingFailureReleasesTheWriterWithoutRollingBackItsEdits()
    {
        using var world = new BepuPhysicsWorld(Vector3.Zero);
        StaticMutationLeaseChecks.AComposingFailureReleasesTheWriterWithoutRollingBackItsEdits(world);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InvalidatedWriterRefusesUseButDisposalStillReleasesTheGate(bool disposeOwner)
    {
        using var world = new BepuPhysicsWorld(Vector3.Zero);
        StaticMutationLeaseChecks.InvalidatedWriterRefusesUseButDisposalStillReleasesTheGate(world, disposeOwner,
            releaseRejectsStaleWriter: true);
    }

    [Fact]
    public void FailedAcquisitionOnADisposedOwnerDoesNotLeakTheWriter()
    {
        using var world = new BepuPhysicsWorld(Vector3.Zero);
        StaticMutationLeaseChecks.FailedAcquisitionOnADisposedOwnerDoesNotLeakTheWriter(world);
    }

    [Fact]
    public void BorrowedViewsRetainReadCapabilitiesWithoutExposingMutation()
    {
        using var world = new BepuPhysicsWorld(Vector3.Zero);
        StaticMutationLeaseChecks.BorrowedViewsRetainReadCapabilitiesWithoutExposingMutation(world);
    }

    static IPhysicsStaticMutationLease Acquire(BepuPhysicsWorld world) => StaticMutationLeaseChecks.Acquire(world);

    static long ReadGeneration(BepuPhysicsWorld world) => StaticMutationLeaseChecks.ReadGeneration(world);
}
