using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Movement;
using KhaozEngine.Navigation;
using KhaozEngine.Tests.Movement.Fixtures;
using Xunit;
using static KhaozEngine.Tests.Movement.Fixtures.PiecesField;

namespace KhaozEngine.Tests.Movement;

/// <summary>A mover over a path world that gets no nearer to its waypoint plans once more and then gives up. What keeps
/// it back for a while costs it no time.</summary>
public sealed class GroundPiecesProgressTests
{
    private const float Dt = PiecesWalk.Dt;
    private const int TenSeconds = 300;

    // Three seconds after the tick that gives the distance to beat.
    private const int Patience = 90;

    private static readonly GroundNavigation Whole = SegmentAdmissionFixture.Flat(128, 64, Tuning.CapsuleRadius);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AMoverOnAWaypointUnderALowDeckPlansOnceMoreAndThenGivesUp(bool heldBefore)
    {
        var tight = TightFloor.Of(underDeck: true) with { FeetAbove = 0.25f };
        using PathWorldLoader pieces = Cut(tight);
        using GroundMoveContext context = tight.Ground();
        var mover = new MoveToRange(pieces.Navigation);
        MoveState body = tight.At(TightFloor.Start);
        var ends = new List<(RangeMoveStatus, int)>();
        RangeSteering steering = default;
        for (int tick = 1, came = 1; tick <= 2 * TenSeconds && steering.Status != RangeMoveStatus.Blocked; tick++)
        {
            steering = Tick();
            if (steering.Status == RangeMoveStatus.Blocked || mover.ActivePathForTests is null)
                ends.Add((steering.Status, tick - came));
            if (heldBefore && tick <= 1 + Patience) continue;
            Vector3 before = body.Position;
            body = context.Step(body, steering.WorldDirection, false, Dt, tight.Tuning);
            if (body.Position != before) came = tick + 1;
        }

        // Where something else held it, the map had not refused it yet.
        if (heldBefore)
        {
            Assert.Equal((RangeMoveStatus.Following, Patience), ends[0]);
            ends.RemoveAt(0);
        }
        Assert.Equal([(RangeMoveStatus.Following, Patience), (RangeMoveStatus.Blocked, Patience)], ends);
        Assert.Equal(Vector2.Zero, steering.WorldDirection);
        // It stood on two waypoints, each far longer than it takes to report one.
        (long count, NavStuckWaypoint? reported) = pieces.World.Stuck.Read();
        NavStuckWaypoint last = reported.GetValueOrDefault();
        Assert.Equal(2, count);
        Assert.Equal(NavRouteAnswer.Unsure, last.Level);
        Assert.Equal(pieces.World.Frame.ColumnOf(body.Position.X, body.Position.Z), (last.Stand.x, last.Stand.z));
        Assert.Equal(RangeMoveStatus.Blocked, Tick().Status);
        mover.Reset();
        Assert.Equal(RangeMoveStatus.Following, Tick().Status);
        mover.Reset();

        RangeSteering Tick() => mover.Tick(body, tight.Tuning, tight.Target, 0.5f, false, Dt, context);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AMoverThatPacesBackAndForthGivesUpOverPiecesOnly(bool overPieces)
    {
        using PathWorldLoader pieces = Field();
        using GroundMoveContext context = Ground();
        NavSpace space = Whole.Graph.Space;
        MoveToRange mover = overPieces ? new(pieces.Navigation) : new(new GridPathPlanner(space), space, (_, _) => true);
        int blocked = 0;
        for (int tick = 1; tick <= 2 * TenSeconds && blocked == 0; tick++)
        {
            MoveState body = At(tick % 2 == 0 ? 5.9f : 5.6f, 5.5f);
            RangeSteering steering = mover.Tick(body, Tuning, Target(90.5f, 5.5f), 0.5f, false, Dt, context);
            if (steering.Status == RangeMoveStatus.Blocked) blocked = tick;
        }
        mover.Reset();

        // Every second tick leads away from the waypoint, and the others cost no time.
        Assert.Equal(overPieces ? 1 + 4 * Patience : 0, blocked);
        (long count, NavStuckWaypoint? last) = pieces.World.Stuck.Read();
        Assert.Equal(overPieces ? 1 : 0, count);
        Assert.Null(last?.Level);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(1, true)]
    public void AMoverThatIsHeldAndThenLetGoArrives(int ticksTooLong, bool pooled)
    {
        using PathWorldLoader pieces = Field();
        using GroundMoveContext context = Ground();
        using PathPlanWorkspaces? pool = pooled ? pieces.Navigation.CreatePlanningWorkspaces(1) : null;
        PiecesWalk walk = Walk(pieces.Navigation, context, follow: pool is null ? null : new() { Planning = new(new(20_000), pool) });
        walk.Go(10);

        Hold(walk, Patience + ticksTooLong);
        Assert.Equal(ticksTooLong > 0, walk.Mover.ActivePathForTests is null);

        // Farther on is another place, where it may stand as long and plan again.
        walk.Go(40);
        Hold(walk, Patience + 10);
        Assert.Equal(RangeMoveStatus.InRange, walk.Go(1500)[^1].Status);
        Assert.Equal(0, pieces.World.Stuck.Read().Count);
    }

    [Fact]
    public void AVerySlowMoverKeepsItsRoute()
    {
        using PathWorldLoader pieces = Field();
        using GroundMoveContext context = Ground();
        PiecesWalk walk = Walk(pieces.Navigation, context, speed: 0.0005f);
        walk.Tick();
        NavPath route = Assert.IsType<NavPath>(walk.Mover.ActivePathForTests);

        Assert.All(walk.Go(TenSeconds), tick => Assert.Equal(RangeMoveStatus.Following, tick.Status));

        Assert.Same(route, walk.Mover.ActivePathForTests);
        Assert.InRange(walk.Feet.X, 5.51f, 5.6f);
        walk.Mover.Reset();
    }

    [Fact]
    public void ARootedMoverLosesNoTime()
    {
        using PathWorldLoader pieces = Field();
        using GroundMoveContext context = Ground();
        PiecesWalk walk = Walk(pieces.Navigation, context);
        walk.Go(10);
        NavPath? route = walk.Mover.ActivePathForTests;
        Hold(walk, 1 + Patience / 2);

        walk.Body = walk.Body with { SpeedScale = 0f };
        Hold(walk, TenSeconds);
        walk.Body = walk.Body with { SpeedScale = 1f };

        Hold(walk, Patience - Patience / 2 - 1);
        Assert.Same(route, walk.Mover.ActivePathForTests);
        Hold(walk, 1);
        Assert.Null(walk.Mover.ActivePathForTests);
    }

    [Fact]
    public void AMoverPushedBesideAMissingBlockWaitsForIt()
    {
        using var pieces = new PathWorldLoader(Whole, InOneSquare);
        pieces.Load(new NavBlockPlace(0, 0));
        using GroundMoveContext context = Ground();
        var walk = new PiecesWalk(new MoveToRange(pieces.Navigation), At(62.5f, 5.5f), Tuning, Target(62.5f, 40.5f), 0.5f,
            run: false, context);
        walk.Go(10);
        NavPath route = Assert.IsType<NavPath>(walk.Mover.ActivePathForTests);
        walk.Body = At(63.9f, walk.Feet.Z);

        Assert.All(walk.Go(TenSeconds), tick => Assert.Equal(RangeMoveStatus.WaitingForPath, tick.Status));
        Assert.Same(route, walk.Mover.ActivePathForTests);

        pieces.Load(new NavBlockPlace(1, 0));
        Assert.Equal(RangeMoveStatus.InRange, walk.Go(1500)[^1].Status);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ASlowMoverThatIsPushedBackTwiceKeepsItsRouteAndArrives(bool overPieces)
    {
        using PathWorldLoader pieces = Field();
        using GroundMoveContext context = Ground();
        PiecesWalk walk = Walk(overPieces ? pieces.Navigation : Whole, context, speed: 0.01f, target: 7.5f);
        walk.Body = At(5.9f, 5.5f) with { SpeedScale = 0.01f };
        walk.Tick();
        NavPath? route = walk.Mover.ActivePathForTests;

        // It needs 200 ticks to come as near as it was.
        foreach (float back in new[] { 5.5f, 5.4f })
        {
            walk.Body = At(back, 5.5f) with { SpeedScale = 0.01f };
            Assert.All(walk.Go(120), tick => Assert.Equal(RangeMoveStatus.Following, tick.Status));
        }

        Assert.Same(route, walk.Mover.ActivePathForTests);
        Assert.Equal(RangeMoveStatus.InRange, walk.Go(1000)[^1].Status);
    }

    // The mover plans again at the end of the first time. Something pushed it back before, unless it begins nearer.
    [Theory]
    [InlineData(5.5f, 1f, 0f, 2, true, true)]
    [InlineData(5.5f, 1f, 0f, 5, true, false)]
    [InlineData(5.5f, 1f, 0.6f, 2, true, true)]
    [InlineData(5.5f, 1f, 1f, 4, true, false)]
    [InlineData(5.95f, 1f, 0f, 3, false, false)]
    [InlineData(5.5f, 0.01f, 0f, 100, false, true)]
    [InlineData(5.95f, 0.01f, 0f, 80, false, true)]
    [InlineData(5.95f, 0.01f, 0f, 100, false, false)]
    public void AMoverThatIsHeldAgainOnlyGivesUpAtTheSamePlace(float from, float speed, float thrown, int ticks,
        bool straighten, bool givesUp)
    {
        using PathWorldLoader pieces = Field();
        using GroundMoveContext context = Ground();
        PiecesWalk walk = Walk(pieces.Navigation, context, straighten: straighten, target: 20.5f);
        walk.Body = At(5.9f, 5.5f);
        walk.Tick();
        walk.Body = At(from, 5.5f) with { SpeedScale = speed };
        Assert.False(IsBlockedWhileHeld(walk, 1 + Patience));

        walk.Body = At(from - thrown, 5.5f) with { SpeedScale = speed };
        walk.Go(ticks);

        Assert.Equal(givesUp, IsBlockedWhileHeld(walk, 1 + Patience));
        walk.Body = walk.Body with { SpeedScale = 1f };
        Assert.Equal(givesUp ? RangeMoveStatus.Blocked : RangeMoveStatus.InRange, walk.Go(200)[^1].Status);
    }

    [Fact]
    public void AMoverThatWalksAfterItsNewPlanGetsItsTimeBack()
    {
        using PathWorldLoader pieces = Field();
        using GroundMoveContext context = Ground();
        PiecesWalk walk = Walk(pieces.Navigation, context, speed: 0.01f);
        walk.Body = At(5.9f, 5.5f) with { SpeedScale = 0.01f };
        walk.Tick();
        walk.Body = At(5.5f, 5.5f) with { SpeedScale = 0.01f };
        Hold(walk, Patience + 50);

        // Four centimetres, and still far behind where it was first.
        walk.Go(20);

        Hold(walk, 80);
        walk.Mover.Reset();
    }

    [Fact]
    public void AMoverThatPassesAWaypointWhileItsRouteChangesHasAllItsTimeAgain()
    {
        using PathWorldLoader pieces = Field();
        using GroundMoveContext context = Ground();
        PiecesWalk walk = Walk(pieces.Navigation, context, target: 15.5f);
        walk.Body = At(5.9f, 5.5f);
        Hold(walk, 2 * Patience - 3);

        // One long tick leads to the waypoint, and on the next one the target is elsewhere.
        RangeSteering steering = walk.Mover.Tick(walk.Body, Tuning, walk.Target, 0.5f, false, 0.1f, context);
        walk.Body = context.Step(walk.Body, steering.WorldDirection, false, 0.1f, Tuning);
        Assert.Equal(6.5f, walk.Feet.X);
        walk.Target = Target(25.5f, 5.5f);

        Hold(walk, 2 * Patience - 5);
        Assert.Equal(RangeMoveStatus.InRange, walk.Go(200)[^1].Status);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AMoverThatIsLetGoInALongTickMovesInIt(bool overPieces)
    {
        using PathWorldLoader pieces = Field();
        using GroundMoveContext context = Ground();
        PiecesWalk walk = Walk(overPieces ? pieces.Navigation : Whole, context, target: 7.5f);
        Hold(walk, 2 * Patience - 5);

        RangeSteering steering = walk.Mover.Tick(walk.Body, Tuning, walk.Target, 0.5f, false, 0.25f, context);

        Assert.Equal(RangeMoveStatus.Following, steering.Status);
        Assert.NotEqual(Vector2.Zero, steering.WorldDirection);
        walk.Body = context.Step(walk.Body, steering.WorldDirection, false, 0.25f, Tuning);
        Assert.Equal(RangeMoveStatus.InRange, walk.Go(50)[^1].Status);
    }

    [Theory]
    [InlineData(1f, false)]
    [InlineData(2f, true)]
    public void AMoverThatIsThrownFarBeginsAnew(float back, bool throughTheAir)
    {
        using PathWorldLoader pieces = Field();
        using GroundMoveContext context = Ground();
        PiecesWalk walk = Walk(pieces.Navigation, context);
        walk.Go(40);
        // The first time is over, and most of the second.
        Hold(walk, 2 * Patience - 5);

        // The last tick that holds it is long enough for a step of 1.5 m towards the waypoint.
        Assert.Equal(RangeMoveStatus.Following,
            walk.Mover.Tick(walk.Body, Tuning, walk.Target, 0.5f, false, 0.25f, context).Status);
        NavPath? route = walk.Mover.ActivePathForTests;
        MoveState there = At(walk.Feet.X - back, 5.5f);
        walk.Body = there with { Grounded = !throughTheAir };
        Assert.Equal(throughTheAir ? RangeMoveStatus.Suspended : RangeMoveStatus.Following, walk.Tick().Status);
        walk.Body = there;

        // It has all its time there, before a new plan too.
        Hold(walk, Patience - 5);
        Assert.Same(route, walk.Mover.ActivePathForTests);
        Hold(walk, Patience);
        Assert.Equal(RangeMoveStatus.InRange, walk.Go(1500)[^1].Status);
    }

    [Theory]
    [InlineData(0.001f, 180, 181)]
    [InlineData(0.012f, 180, 270)]
    [InlineData(0.0001f, 1, 2 * TenSeconds)]
    public void AMoverThatTremblesGivesUp(float metres, int every, int latest)
    {
        using PathWorldLoader pieces = Field();
        using GroundMoveContext context = Ground();
        PiecesWalk walk = Walk(pieces.Navigation, context);
        var noise = new Random(1);
        List<WalkTick> ticks = walk.Go(2 * TenSeconds, tick =>
            walk.Body = At(5.5f + (tick % every == 0 ? metres * (every == 1 ? noise.NextSingle() : 1f) : 0f), 5.5f));
        walk.Mover.Reset();

        Assert.InRange(ticks.FindIndex(tick => tick.Status == RangeMoveStatus.Blocked), 2 * Patience, latest);
    }

    [Fact]
    public void AMoverWhoseRoutesBeginWithTwoWaypointsInTurnGivesUp()
    {
        using PathWorldLoader pieces = Field();
        using GroundMoveContext context = Ground();
        PiecesWalk walk = Walk(pieces.Navigation, context, follow: new() { CorridorTolerance = 0.0001f });
        var waypoints = new HashSet<Vector2>();
        List<WalkTick> ticks = walk.Go(TenSeconds, tick =>
        {
            if (walk.Mover.ActivePathForTests is { } route)
                waypoints.Add(route.Waypoints[walk.Mover.ActiveWaypointIndexForTests].Position);
            // It trembles across the border of two cells.
            float beside = tick / 20 % 2 == 0 ? -0.001f : 0.001f;
            walk.Body = At(6f + beside, 5.5f + beside);
        });
        walk.Mover.Reset();

        Assert.True(waypoints.Count > 1);
        Assert.Contains(ticks, tick => tick.Status == RangeMoveStatus.Blocked);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AMoverWhoseTargetCirclesOnlyGivesUpWhenItIsHeld(bool held)
    {
        using PathWorldLoader pieces = Field();
        using GroundMoveContext context = Ground();
        PiecesWalk walk = Walk(pieces.Navigation, context);
        walk.Body = At(30.5f, 30.5f);
        MoveState place = walk.Body;
        List<WalkTick> ticks = walk.Go(2 * TenSeconds, tick =>
        {
            if (held) walk.Body = place;
            (float sin, float cos) = MathF.SinCos(tick * MathF.Tau / 90f);
            walk.Target = Target(30.5f + 8f * cos, 30.5f + 8f * sin);
        });
        walk.Mover.Reset();

        Assert.Equal(held ? 2 * Patience : -1, ticks.FindIndex(tick => tick.Status == RangeMoveStatus.Blocked));
    }

    [Fact]
    public void AMoverThatIsCarriedToAnotherPlaceMayStandThereAsLong()
    {
        using PathWorldLoader pieces = Field();
        using GroundMoveContext context = Ground();
        PiecesWalk walk = Walk(pieces.Navigation, context, follow: new() { CorridorTolerance = 0.5f });
        walk.Body = At(10.5f, 5.5f);
        Hold(walk, 30);
        NavPath? first = walk.Mover.ActivePathForTests;

        // Backwards, too slowly for a throw, until a new plan begins with another waypoint.
        for (int tick = 1; tick <= 45; tick++)
        {
            walk.Body = At(10.5f - 0.05f * tick, 5.5f);
            Assert.Equal(RangeMoveStatus.Following, walk.Tick().Status);
        }
        walk.Body = At(8.25f, 5.5f);
        NavPath route = Assert.IsType<NavPath>(walk.Mover.ActivePathForTests);
        Assert.NotSame(first, route);

        // With the time of the first place it would plan by itself after 16 ticks.
        Hold(walk, 60);
        Assert.Same(route, walk.Mover.ActivePathForTests);
        walk.Mover.Reset();
    }

    [Fact]
    public void AMoverThatTurnsToAFartherWaypointGetsItsTimeBackOnTheWay()
    {
        using PathWorldLoader pieces = Field();
        using GroundMoveContext context = Ground();
        PiecesWalk walk = Walk(pieces.Navigation, context, straighten: true);
        walk.Body = At(30.5f, 5.5f);
        walk.Target = Target(33.5f, 5.5f);
        Hold(walk, 80);

        walk.Target = Target(20.5f, 5.5f);
        walk.Go(5);
        NavPath route = Assert.IsType<NavPath>(walk.Mover.ActivePathForTests);
        Assert.InRange(walk.Feet.X, 29f, 30f);

        Hold(walk, 80);
        Assert.Same(route, walk.Mover.ActivePathForTests);
        walk.Mover.Reset();
    }

    [Fact]
    public void AMoverThatABeltCarriedAwayEndsSixSecondsAfterItsNewPlan()
    {
        using PathWorldLoader pieces = Field();
        using GroundMoveContext context = Ground();
        PiecesWalk walk = Walk(pieces.Navigation, context, straighten: true);
        walk.Go(40);
        float from = walk.Feet.X;
        for (int tick = 1; tick <= 50; tick++)
        {
            walk.Body = At(from - 0.03f * tick, 5.5f);
            Assert.Equal(RangeMoveStatus.Following, walk.Tick().Status);
        }
        walk.Body = At(from - 1.5f, 5.5f);

        // The belt took 50 of the 90 ticks before the new plan.
        Hold(walk, 40 + 2 * Patience - 5);
        Assert.True(IsBlockedWhileHeld(walk, 10));
    }

    [Fact]
    public void AMoverThatIsHeldForEverGivesUpAndHasAllItsTimeAgainAfterAReset()
    {
        using PathWorldLoader pieces = Field();
        using GroundMoveContext context = Ground();
        PiecesWalk walk = Walk(pieces.Navigation, context);

        for (int time = 0; time < 2; time++)
        {
            Hold(walk, 2 * Patience);
            Assert.True(IsBlockedWhileHeld(walk, 1));
            walk.Mover.Reset();
        }
    }

    [Theory]
    [InlineData(false, 29)]
    [InlineData(false, 30)]
    [InlineData(true, 29)]
    [InlineData(true, 30)]
    public void AWaypointWithoutAYesForThirtyTicksIsCountedOnce(bool unsure, int ticks)
    {
        // Above the floor the deck could carry the body too. Below it nothing does.
        TightFloor tight = TightFloor.Of(underDeck: true), wrong = tight with { FeetAbove = unsure ? 0.25f : -0.4f };
        using PathWorldLoader pieces = Cut(tight);
        using GroundMoveContext context = tight.Ground();
        var mover = new MoveToRange(pieces.Navigation);
        Tick(tight.At(TightFloor.Start));

        for (int tick = 0; tick < ticks; tick++)
            Assert.Equal(RangeMoveStatus.Following, Tick(wrong.At(Waypoint())).Status);
        MoveState body = tight.At(Waypoint());
        RangeMoveStatus status = default;
        for (int tick = 0; tick < 2 * TenSeconds && status != RangeMoveStatus.InRange; tick++)
        {
            RangeSteering steering = Tick(body);
            status = steering.Status;
            body = context.Step(body, steering.WorldDirection, false, Dt, tight.Tuning);
        }

        Assert.Equal(RangeMoveStatus.InRange, status);
        (long count, NavStuckWaypoint? last) = pieces.World.Stuck.Read();
        Assert.Equal(ticks < 30 ? 0 : 1, count);
        if (last is { } stuck) Assert.Equal(unsure ? NavRouteAnswer.Unsure : NavRouteAnswer.No, stuck.Level);

        RangeSteering Tick(MoveState from) => mover.Tick(from, tight.Tuning, tight.Target, 0.5f, false, Dt, context);
        Vector2 Waypoint()
            => Assert.IsType<NavPath>(mover.ActivePathForTests).Waypoints[mover.ActiveWaypointIndexForTests].Position;
    }

    [Fact]
    public void AStricterWindowEndsTheWalkAfterTheVerdictIsNoted()
    {
        var tight = TightFloor.Of(underDeck: true);
        using PathWorldLoader pieces = Cut(tight);
        using GroundMoveContext context = tight.Ground();
        var mover = new MoveToRange(pieces.Navigation, null, new RouteApproachOptions { Stall = new(29, 0.02f) });
        mover.Tick(tight.At(TightFloor.Start), tight.Tuning, tight.Target, 0.5f, false, Dt, context);
        MoveState body = (tight with { FeetAbove = 0.25f }).At(
            Assert.IsType<NavPath>(mover.ActivePathForTests).Waypoints[mover.ActiveWaypointIndexForTests].Position);

        int ticks = 1;
        while (ticks < TenSeconds && mover.Tick(body, tight.Tuning, tight.Target, 0.5f, false, Dt, context).Status
            != RangeMoveStatus.Blocked) ticks++;

        Assert.Equal(30, ticks);
        Assert.Equal(1, pieces.World.Stuck.Read().Count);
    }

    private static PathWorldLoader Field() => new PathWorldLoader(Whole, InOneSquare).LoadAll();

    private static PathWorldLoader Cut(TightFloor tight)
    {
        GroundNavigation whole = tight.Bake();
        return new PathWorldLoader(whole, PathWorldPlace.AtTheOrigin(whole.Footprint.Columns.Options)).LoadAll();
    }

    private static PiecesWalk Walk(GroundNavigation map, GroundMoveContext context, float speed = 1f, bool straighten = false,
        PathFollowConfig? follow = null, float target = 90.5f)
        => new(new MoveToRange(map, follow, new RouteApproachOptions { StraightenRoutes = straighten }),
            At(5.5f, 5.5f) with { SpeedScale = speed }, Tuning, Target(target, 5.5f), 0.5f, run: false, context);

    private static void Hold(PiecesWalk walk, int ticks) => Assert.False(IsBlockedWhileHeld(walk, ticks));

    // Something that the map does not know keeps the body where it is.
    private static bool IsBlockedWhileHeld(PiecesWalk walk, int ticks)
    {
        MoveState place = walk.Body;
        bool blocked = false;
        for (int tick = 0; tick < ticks; tick++)
        {
            blocked |= walk.Tick().Status == RangeMoveStatus.Blocked;
            walk.Body = place;
        }
        return blocked;
    }
}
