using System;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Movement;
using KhaozEngine.Navigation;
using KhaozEngine.Physics;
using KhaozEngine.Tests.Movement.Fixtures;
using Xunit;

namespace KhaozEngine.Tests.Movement;

/// <summary>Bodies near an edge that has something else beside it.</summary>
public sealed class EdgeShapesWayBackTests
{
    private const float Dt = PiecesWalk.Dt;
    private static readonly MoveTuning Tuning = ContactDropFixture.Tuning with { CapsuleRadius = 0.3f, WalkSpeed = 2f, RunSpeed = 4f };

    // The step is as high as a body climbs and square to the edge. Its face takes the stands beside it.
    [Theory]
    [InlineData(-0.18f)]
    [InlineData(-0.26f)]
    public void ABodyThatWalkedAgainstAStepAcrossTheLedgeComesBack(float x)
    {
        const float high = 2.25f;
        using var scene = Scene(high, (world, builder) =>
            ContactNavigationFixture.Box(world, builder, "step", new(-8, 0, 0), new(0, high + Tuning.StepHeight, 8)));
        var up = new Vector3(0f, Tuning.CapsuleHalfHeight, 0f);
        var body = new MoveState { Position = new Vector3(x, high, -0.9f) + up, Grounded = true, SpeedScale = 1f };
        for (int tick = 0; tick < 40; tick++) body = scene.Context.Step(body, Vector2.UnitY, false, Dt, Tuning);
        ComesBack(scene, body.Position - up, new(-0.625f, high, -1.875f));
    }

    // The middle of the body is over ground with a low ceiling, which ends below the edge.
    [Fact]
    public void ABodyOverAnOverhangBelowTheEdgeComesBack()
    {
        using var scene = Scene(5.5f, (world, builder) =>
        {
            // A brace against the wall of the ledge, too steep to stand on.
            var at = new Vector3(0.125f, 1.2f, 0f);
            StaticHandle brace = world.AddStatic(new BoxShape(new Vector3(0.9f, 0.03f, 8f)),
                new Pose(at, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 75f * MathF.PI / 180f)));
            builder.Add(brace, 0, int.MaxValue, new("world", "brace"), at - new Vector3(0.3f, 0.95f, 8f), at + new Vector3(0.3f, 0.95f, 8f));
        });
        ComesBack(scene, new(0.05f, 5.5f, 0.125f), new(-1.625f, 5.5f, 0.125f));
    }

    private static ContactDropFixture Scene(float height, Action<IPhysicsWorld, OrdinaryMovementRegistration.Builder> install)
        => new(height, Tuning, new(-3f, -3f, 3f, 3f, 0.25f, 10, 14, Tuning.MaxSlopeRadians, 4096, 16384), install: install);

    private static void ComesBack(ContactDropFixture scene, Vector3 feet, Vector3 goal)
    {
        GroundNavigation whole = scene.Capture.BuildProfile(Tuning, default, new GroundProfileOptions { MaxDropMetres = 6 });
        using var pieces = new PathWorldLoader(whole).LoadAll();
        var up = new Vector3(0f, Tuning.CapsuleHalfHeight, 0f);
        foreach (GroundNavigation map in new[] { whole, pieces.Navigation })
        {
            var body = new MoveState { Position = feet + up, Grounded = true, SpeedScale = 1f };
            for (int tick = 0; tick < 15; tick++) body = NpcGroundMovement.Hold(body, Dt, Tuning, scene.Context);
            Assert.True(body.Grounded && body.Position.Y - up.Y > feet.Y - 0.1f, "The controller does not hold the body there.");
            var walk = new PiecesWalk(new MoveToRange(map, null, new() { Stall = new(15, 0.1f) }), body, Tuning, ReachTarget.Point(goal + up), 0.25f, run: false, scene.Context);
            Vector3 start = walk.Feet;
            RangeMoveStatus status = walk.Go(300)[^1].Status;
            Assert.True(status == RangeMoveStatus.InRange, FormattableString.Invariant($"From {start} it ends {status} at {walk.Feet}. The way back from the start leads to {map.Map.WayBack(start)}."));
        }
    }
}
