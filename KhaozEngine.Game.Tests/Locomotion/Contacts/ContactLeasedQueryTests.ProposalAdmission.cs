using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Locomotion.Contacts;
using KhaozEngine.Physics;
using Xunit;

namespace KhaozEngine.Tests.Locomotion.Contacts;

public partial class ContactLeasedQueryTests
{
    [Theory, Trait("Category", "NativePhysics")]
    [InlineData(false)]
    [InlineData(true)]
    public void SupportAdmissionPublishesProgressAndTheSelectedOwner(bool bank)
    {
        using var geometry = bank ? FootSupportScenes.Bank(SceneVariant.Box)
            : FootSupportScenes.Floor(SceneVariant.Box);
        using var scene = new QueryScene(geometry);
        var state = new FramedMovementState(new MoveState
        {
            Position = new(-0.5f, 0.751f, 0),
            Grounded = true,
            FacingYaw = -0f,
            SpeedScale = 0.75f,
            Commitment = new MovementCommitment(3, Vector2.UnitX, 6, 5, 1f / 30, 4)
        }, scene.Lease.Frame, new(Room, new MovementSupportKey("world", "bank"), scene.Lease.Identity));
        var start = state.State with { Commitment = default };
        var floor = new MovementSupportKey("world", "floor");
        var bankOwner = new MovementSupportKey("world", "bank");
        StaticHandle? bankHandle = bank ? geometry["bank"] : null;
        scene.Environment.OnContactSupport = (in MovementContactSupportRequest request, out MovementContactSupportBinding binding) =>
        {
            MovementSupportKey owner = bankHandle is { } handle && request.Static == handle ? bankOwner : floor;
            binding = new(owner, Room, null, scene.Lease.Identity);
            return MovementAvailability.Known;
        };
        if (bank) start.Position.X = 0.5f;
        state = new(start, state.Frame, new(Room, floor, scene.Lease.Identity));
        for (int tick = 0; tick < 8; tick++)
        {
            var actual = Step(state);
            Assert.Equal(MovementStepOutcome.Advanced, actual.Outcome);
            Assert.True(actual.State.State.Grounded);
            Assert.True(actual.State.State.SupportGranted);
            Assert.True(actual.State.State.Position.X > state.State.Position.X);
            state = actual.State;
        }
        Assert.Equal(bank ? bankOwner : floor, state.Selection!.Value.Support);
        if (bank)
        {
            Assert.True(state.State.Position.X > 1.1f);
            Assert.InRange(state.State.Position.Y, 1.0009f, 1.0011f);
        }

        MovementStepResult Step(FramedMovementState basis) => ContactController.StepLeased(basis, Vector2.UnitX,
            1, false, false, 1f / 30, Tuning, new(WaterTraversalMode.DryOnly), scene.Lease);
    }
}
