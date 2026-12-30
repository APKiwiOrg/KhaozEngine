using System;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Physics;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Tests.Locomotion.Contacts.CapturedStairExplicitSweepTests;

namespace KhaozEngine.Tests.Locomotion.Contacts;

[Collection("AllocSensitive")]
public sealed class CapturedStairAllocationTests(ITestOutputHelper output) : IDisposable
{
    readonly SupportQueryDiagnostics.ThreadState prior =
        SupportQueryDiagnostics.Exchange(SupportQueryDiagnostics.ThreadState.Fresh(true));

    [Theory, Trait("Category", "NativePhysics")]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Issue", "2086")]
    public void CapturedStairWarmAcquisitionRetainsOnlyNamedTokenBytes(bool compound)
    {
        var tokens = ContactLifetimeAllocationTests.Inventory();
        long ceiling = tokens.Movement + tokens.Physics + tokens.Pin;
        using var fixture = Fixture(compound);
        var input = fixture.StateAtFeet(new(0, 0.5f, -0.25f));
        var cold = fixture.StepTowards(input, Vector2.UnitY, Dt);
        var prime = fixture.StepTowards(input, Vector2.UnitY, Dt);
        MovementStepResult measured = default;
        long bytes = AllocationMeasurement.Measure("captured stairs acquired", () =>
            measured = fixture.StepTowards(input, Vector2.UnitY, Dt));
        var capture = new TickCapture(fixture);
        fixture.RecordBindings = true;
        var checkedResult = capture.Step(input, Vector2.UnitY);
        AssertAccepted(fixture, input, checkedResult, capture.Reads);
        Assert.Equal(cold, prime);
        Assert.Equal(prime, measured);
        Assert.Equal(measured, checkedResult);
        Assert.True(fixture.Producer.Disposed);
        Assert.True(capture.Counts.GroundSubsteps > 0);

        fixture.RecordBindings = false;
        var acquired = fixture.Producer.Acquire();
        Assert.Equal(MovementAvailability.Known, acquired.Status);
        using var lease = (MovementQueryLease)acquired.Lease!;
        var borrowedCold = fixture.StepWithLease(input, Vector2.UnitY, Dt, lease);
        var borrowedPrime = fixture.StepWithLease(input, Vector2.UnitY, Dt, lease);
        MovementStepResult borrowed = default;
        long borrowedBytes = AllocationMeasurement.Measure("captured stairs borrowed", () =>
            borrowed = fixture.StepWithLease(input, Vector2.UnitY, Dt, lease));
        Assert.Equal(borrowedCold, borrowedPrime);
        Assert.Equal(borrowedPrime, borrowed);
        Assert.Equal(measured, borrowed);
        output.WriteLine($"Compound {compound}. Movement/release {tokens.Movement} B, physics {tokens.Physics} B, " +
            $"producer pin {tokens.Pin} B, acquired {bytes} B, borrowed {borrowedBytes} B.");
        Assert.Equal((ceiling, 0L), (bytes, borrowedBytes));
    }

    public void Dispose() => SupportQueryDiagnostics.Exchange(prior);
}
