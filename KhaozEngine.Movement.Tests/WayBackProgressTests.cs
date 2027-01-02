using System;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Movement;
using KhaozEngine.Navigation;
using KhaozEngine.Tests.Movement.Fixtures;
using Xunit;

namespace KhaozEngine.Tests.Movement;

/// <summary>The time that a mover over a path world gives a body on its way back from an edge.</summary>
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
        using PathWorldLoader pieces = Pieces(scene);
        PiecesWalk walk = Walk(scene, pieces, new(0.15f, high, 0f), new(-1.5f, high, 0f), 0.25f);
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

    // The nearest stand lies on the floor right below the edge, and no step leads down there.
    [Fact]
    public void AWayBackThatLeadsNowhereEndsAfterTheTimeOfAStuckBody()
    {
        const float front = 0.3f, high = 0.6f;
        using var scene = new ContactDropFixture(front, Tuning, Bake,
            install: (world, builder) => ContactNavigationFixture.Box(world, builder, "carrying", new(-8, 0, -8), new(0, high, 0)));
        using PathWorldLoader pieces = Pieces(scene);
        PiecesWalk walk = Walk(scene, pieces, new(0.15f, high, 0.25f), new(-1.5f, front, 0.75f), 0.65f);
        Assert.NotNull(pieces.Navigation.Map.WayBack(walk.Feet));

        int tick = 1;
        for (RangeMoveStatus status; (status = walk.Tick().Status) != RangeMoveStatus.Blocked; tick++)
        {
            Assert.Equal(RangeMoveStatus.Following, status);
            Assert.InRange(tick, 1, GivesUp);
        }

        Assert.Equal(GivesUp, tick);
        Assert.Equal(high, walk.Feet.Y, 2);
    }

    private static PathWorldLoader Pieces(ContactDropFixture scene)
        => new PathWorldLoader(scene.Capture.BuildProfile(Tuning, default, new GroundProfileOptions { MaxDropMetres = 6 })).LoadAll();

    private static PiecesWalk Walk(ContactDropFixture scene, PathWorldLoader pieces, Vector3 feet, Vector3 goal, float range)
    {
        var body = new MoveState { Position = feet + Up, Grounded = true, SpeedScale = 1f };
        for (int tick = 0; tick < 15; tick++) body = NpcGroundMovement.Hold(body, PiecesWalk.Dt, Tuning, scene.Context);
        Assert.Equal(feet.Y, body.Position.Y - Up.Y, 2);
        return new(new MoveToRange(pieces.Navigation), body, Tuning, ReachTarget.Point(goal + Up), range, run: false, scene.Context);
    }
}
