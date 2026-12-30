using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Locomotion.Contacts;
using KhaozEngine.Physics;
using KhaozEngine.Tests.Locomotion.Fixtures;
using Xunit;

namespace KhaozEngine.Tests.Locomotion.Contacts;

public sealed class LyingLogLeasedTraversalTests
{
    public static IEnumerable<object[]> LogRows() => ContactFollowupTraversalTests.LogRows();

    [Theory]
    [MemberData(nameof(LogRows))]
    public void LyingLogLeasedTraversalAdvances(bool capsule, float radius, bool aboutX, int sign, bool stopOnProp)
    {
        var (scene, obstacle, direction) = ContactFollowupScenes.Log(capsule, radius, aboutX);
        using (scene)
        using (IPhysicsWorldQueryView view = scene.Physics.CreateQueryViewExcludingStatics([]))
        {
            Vector2 along = sign * direction;
            Vector2 target = stopOnProp ? Vector2.Zero : 0.75f * along;
            Vector3 feet = new(-0.75f * along.X, 0, -0.75f * along.Y);
            var tuning = MoveTuning.Default with { WalkSpeed = 1 };
            var environment = new EnvironmentAcquisitionFixture(view)
            { ContactSupportEnabled = true, Point = new(MovementAvailability.Known, new("world", "room"), null, false, 0, null) };
            environment.OnContactSupport = (in MovementContactSupportRequest _, out MovementContactSupportBinding binding) =>
            {
                binding = new(new("world", "prop"), new("world", "room"), null, environment.Identity);
                return MovementAvailability.Known;
            };
            environment.OnCoverage = (in MovementMediumSweepQuery _, Span<MovementCoverageSpan> spans, Span<MovementDomainContact> _) =>
            {
                spans[0] = new(0, 1, 0, 0, true);
                return new(MovementAvailability.Known, 1, 1, 0, 0, 0, environment.Identity);
            };
            MoveState state = new() { Position = feet + new Vector3(0, tuning.CapsuleHalfHeight + 0.001f, 0), Grounded = true };
            bool supported = false;
            for (int tick = 0; tick < ContactFollowupTraversalTests.MaxTicks; tick++)
            {
                var acquired = environment.Acquire();
                Assert.Equal(MovementAvailability.Known, acquired.Status);
                using var lease = Assert.IsType<MovementQueryLease>(acquired.Lease);
                Vector2 remaining = target - new Vector2(state.Position.X, state.Position.Z);
                float dt = MathF.Min(1f / 60, remaining.Length());
                if (dt == 0) dt = 1f / 60;
                var input = new FramedMovementState(state, lease.Frame, new(new("world", "room"), null, lease.Identity));
                Vector2 command = remaining.LengthSquared() > 0 ? Vector2.Normalize(remaining) : Vector2.Zero;
                var result = ExplicitCharacterMovement.StepTowards(input, command, false, dt, tuning,
                    new(WaterTraversalMode.DryOnly), lease);
                Assert.Equal(MovementStepOutcome.Advanced, result.Outcome);
                state = result.State.State;
                feet = state.Position - new Vector3(0, tuning.CapsuleHalfHeight + 0.001f, 0);
                supported |= feet.Y > radius;
                if (Vector2.Distance(new(feet.X, feet.Z), target) <= 0.001f && state.StepDeltaY == 0) break;
            }
            Assert.True(supported);
            Assert.True(Vector2.Distance(new(feet.X, feet.Z), target) <= 0.001f, $"Stopped at {feet}");
            var query = new FootSupportQuery(target, feet.Y, ContactFollowupTraversalTests.FootRadius,
                tuning.StepHeight, tuning.StepHeight, ContactFollowupTraversalTests.CosMaxSlope);
            var oracle = ContactFollowupScenes.LogSupport(capsule, radius, aboutX, query);
            Assert.InRange(Math.Abs(feet.Y - oracle.Height), 0, 0.001);
            Assert.Equal(stopOnProp ? obstacle : scene["floor"], oracle.Static);
        }
    }
}
