using System;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Movement;
using KhaozEngine.Navigation;
using KhaozEngine.Tests.Movement.Fixtures;
using Xunit;

namespace KhaozEngine.Tests.Movement;

/// <summary>The time that a mover gives a body on its way back from an edge, without any option.</summary>
public sealed class WayBackProgressTests
{
    // The first tick gives the distance to beat. The time runs out once before the new plan and once after it.
    private static readonly int GivesUp = 1 + 2 * (int)Math.Round(WaypointProgress.PatienceSeconds / PiecesWalk.Dt);

    private static readonly MoveTuning Tuning = ContactDropFixture.Tuning with { CapsuleRadius = 0.3f, WalkSpeed = 2f, RunSpeed = 4f };
    private static readonly PhysicsNavBakeOptions Bake = new(-2.125f, -2.125f, 1.875f, 1.875f, 0.25f, 10, 14, Tuning.MaxSlopeRadians, 4096, 16384);
    private static readonly Vector3 Up = new(0f, Tuning.CapsuleHalfHeight, 0f);

    [Fact]
    public void ABodyThatNeedsLongerForItsWayBackThanAStuckOneHasArrives()
    {
        const float high = 4f;
        using var scene = new ContactDropFixture(high, Tuning, Bake);
        using PathWorldLoader pieces = new PathWorldLoader(Whole(scene.Capture)).LoadAll();
        PiecesWalk walk = Walk(scene.Context, pieces.Navigation, new(0.15f, high, 0f), new(-1.5f, high, 0f), 0.25f);
        Assert.NotNull(pieces.Navigation.Map.WayBack(walk.Feet));

        walk.Body = walk.Body with { SpeedScale = 0.02f };
        int back = 0;
        for (; !pieces.Navigation.AllowsSegment(walk.Feet, walk.Feet); back++)
        {
            Assert.InRange(back, 0, 10 * GivesUp);
            RangeMoveStatus status = walk.Tick().Status;
            Assert.True(status == RangeMoveStatus.Following, FormattableString.Invariant($"On tick {back + 1} it says {status} at {walk.Feet}."));
        }

        Assert.True(back > GivesUp, $"The way back took only {back} ticks.");
        walk.Body = walk.Body with { SpeedScale = 1f };
        Assert.Equal(RangeMoveStatus.InRange, walk.Go(200)[^1].Status);
    }

    // It is pushed along the edge, so its route leads on past another stand than the one that is the nearest now.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ABodyThatIsPushedBackToItsEdgeComesBackAgain(bool overPieces)
    {
        const float high = 4f;
        using var scene = new ContactDropFixture(high, Tuning, Bake);
        GroundNavigation whole = Whole(scene.Capture);
        using PathWorldLoader pieces = new PathWorldLoader(whole).LoadAll();
        PiecesWalk walk = Walk(scene.Context, overPieces ? pieces.Navigation : whole, new(0.15f, high, 0f), new(-1.5f, high, 0f), 0.25f, run: true);
        for (int tick = 0; !whole.AllowsSegment(walk.Feet, walk.Feet) || walk.Mover.ActiveWaypointIndexForTests == 0; tick++)
        {
            Assert.InRange(tick, 0, 60);
            Assert.Equal(RangeMoveStatus.Following, walk.Tick().Status);
        }

        walk.Body = walk.Body with { Position = new Vector3(0.1f, high, 1.3f) + Up };
        Assert.NotNull(whole.Map.WayBack(walk.Feet));
        Assert.Equal(RangeMoveStatus.InRange, walk.Go(GivesUp / 2)[^1].Status);
    }

    private static GroundNavigation Whole(PhysicsNavBake capture)
        => capture.BuildProfile(Tuning, default, new GroundProfileOptions { MaxDropMetres = 6 });

    private static PiecesWalk Walk(GroundMoveContext context, GroundNavigation map, Vector3 feet, Vector3 goal, float range, bool run = false)
    {
        var body = new MoveState { Position = feet + Up, Grounded = true, SpeedScale = 1f };
        for (int tick = 0; tick < 15; tick++) body = NpcGroundMovement.Hold(body, PiecesWalk.Dt, Tuning, context);
        Assert.Equal(feet.Y, body.Position.Y - Up.Y, 2);
        return new(new MoveToRange(map), body, Tuning, ReachTarget.Point(goal + Up), range, run, context);
    }
}
