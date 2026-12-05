using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Physics;
using KhaozEngine.Tests.Physics;
using Xunit;

namespace KhaozEngine.Tests.Locomotion.Contacts;

public sealed partial class CapturedStairExplicitSweepTests
{
    public static IEnumerable<object[]> LifetimeFaults()
    {
        foreach (string fault in new[] { "remove", "reuse", "registration", "expired", "disposed", "scope" })
            foreach (object[] row in PhysicsBackendWorlds.WithBackends([[false, fault], [true, fault]]))
                yield return row;
    }

    [Theory, Trait("Category", "PhysicsParity")]
    [MemberData(nameof(LifetimeFaults))]
    public void CapturedStairRegistrationAndLeaseFailuresHoldAtomically(bool compound, string fault, bool candidate)
    {
        using var fixture = Fixture(compound, candidate: candidate);
        fixture.RecordBindings = true;
        var input = fixture.StateAtFeet(new(0, 0.5f, -0.25f));
        var capture = new TickCapture(fixture);
        var control = capture.Step(input, Vector2.UnitY);
        AssertAccepted(fixture, input, control, capture.Reads);
        Assert.NotEmpty(fixture.Bindings);
        StaticHandle selected = fixture.Bindings[^1].Request.Static!.Value;

        if (fault is "remove" or "reuse")
        {
            var oldNative = candidate ? default : CertifiedGeneralSweepFixture.Static(fixture.Scene.World, selected);
            long generation = fixture.StaticGeneration;
            fixture.World.RemoveStatic(selected);
            if (fault == "reuse")
            {
                var tread = fixture.ReplacementTread();
                var corners = CapturedStairSweepFixture.TopCorners(tread);
                Vector3 top = (corners[0] + corners[2]) * 0.5f;
                StaticHandle replacement = fixture.World.AddStatic(tread, Pose.Identity);
                AssertReplacementTop(fixture, selected, replacement, top);
                if (!candidate)
                {
                    var reused = CertifiedGeneralSweepFixture.Static(fixture.Scene.World, replacement);
                    Assert.Equal(oldNative.Handle.Value, reused.Handle.Value);
                }
                Assert.NotEqual(selected, replacement);
            }
            Assert.True(fixture.StaticGeneration > generation);
            fixture.View.Reset();
            int analytic = fixture.Producer.AnalyticGroundCalls, bindings = fixture.Producer.ContactSupportCalls;
            var stale = fixture.Producer.Acquire();
            stale.Lease?.Dispose();
            Assert.NotEqual(MovementAvailability.Known, stale.Status);
            Assert.Equal(default, fixture.View.Counts);
            Assert.Equal(analytic, fixture.Producer.AnalyticGroundCalls);
            Assert.Equal(bindings, fixture.Producer.ContactSupportCalls);
            // The previously published interval cannot be reused after its disposal or the mutation.
            AssertHeld(input, fixture.StepWithLease(input, Vector2.UnitY, Dt, fixture.LastLease!));
            Assert.Equal(input, fixture.StateAtFeet(new(0, 0.5f, -0.25f)));
            return;
        }

        var producer = fault == "scope" ? fixture.CreateProducer(new(new(-0.1f), new(0.1f),
            0.1f, 0.1f, CapturedStairSweepFixture.Room, CapturedStairSweepFixture.QueryIdentity, fixture.Scope.Frame)) : fixture.Producer;
        var acquired = producer.Acquire();
        Assert.Equal(MovementAvailability.Known, acquired.Status);
        using var lease = (MovementQueryLease)acquired.Lease!;
        if (fault == "registration") fixture.InvalidateRegistration();
        if (fault == "expired") producer.Fault = "stale-pin";
        if (fault == "disposed") lease.Dispose();
        fixture.View.Reset();
        int analyticBefore = producer.AnalyticGroundCalls, bindingsBefore = producer.ContactSupportCalls;
        AssertHeld(input, fixture.StepWithLease(input, Vector2.UnitY, Dt, lease));
        if (fault != "registration")
        {
            Assert.Equal(default, fixture.View.Counts);
            Assert.Equal(analyticBefore, producer.AnalyticGroundCalls);
            Assert.Equal(bindingsBefore, producer.ContactSupportCalls);
        }
        Assert.Equal(input, fixture.StateAtFeet(new(0, 0.5f, -0.25f)));
    }

    static void AssertReplacementTop(CapturedStairSweepFixture fixture, StaticHandle removed,
        StaticHandle replacement, Vector3 center)
    {
        var others = fixture.StairHandles.Append(fixture.Approach).Append(fixture.Landing)
            .Where(handle => handle != removed).ToArray();
        using var selected = fixture.World.CreateQueryViewExcludingStatics(others);
        Assert.True(selected.Raycast(center + Vector3.UnitY, -Vector3.UnitY, 2, out var hit, QueryFilter.StaticsOnly));
        Assert.Equal(replacement, hit.Body);
        Assert.InRange(Vector3.Distance(hit.Point, center), 0, 0.00025f);
        Assert.InRange(Vector3.Distance(hit.Normal, Vector3.UnitY), 0, 0.00001f);
    }

    static void AssertHeld(FramedMovementState input, MovementStepResult result)
    {
        Assert.Equal(MovementStepOutcome.EnvironmentUnresolved, result.Outcome);
        Assert.Equal(MovementStepResult.HoldState(input.State) with { ClimbRateEwma = 0 }, result.State.State);
        Assert.Equal(input.Frame, result.State.Frame);
        Assert.Null(result.State.Selection);
    }

    public static IEnumerable<object[]> WarmAcquisitionLayouts() => PhysicsBackendWorlds.WithBackends([[false], [true]]);

    [Theory, MemberData(nameof(WarmAcquisitionLayouts)), Trait("Category", "PhysicsParity")]
    [Trait("Issue", "2086")]
    public void CapturedStairWarmAcquisitionRetainsOnlyNamedTokenBytes(bool compound, bool candidate)
    {
        var tokens = ContactLifetimeAllocationTests.Inventory(candidate);
        long ceiling = tokens.Movement + tokens.Physics + tokens.Pin;
        using var fixture = Fixture(compound, candidate: candidate);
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
}
