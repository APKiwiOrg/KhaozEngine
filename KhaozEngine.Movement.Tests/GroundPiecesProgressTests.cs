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

    // The first tick at a place gives the distance that the others have to beat.
    private static readonly int Patience = (int)Math.Ceiling(WaypointProgress.PatienceSeconds / Dt);

    private static readonly GroundNavigation Whole = SegmentAdmissionFixture.Flat(128, 64, Tuning.CapsuleRadius);

    [Fact]
    public void AMoverOnAWaypointUnderALowDeckPlansOnceMoreAndThenGivesUp()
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
            Vector3 before = body.Position;
            body = context.Step(body, steering.WorldDirection, false, Dt, tight.Tuning);
            if (body.Position != before) came = tick + 1;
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
        for (int tick = 1; tick <= TenSeconds && blocked == 0; tick++)
        {
            MoveState body = At(tick % 2 == 0 ? 5.9f : 5.6f, 5.5f);
            RangeSteering steering = mover.Tick(body, Tuning, Target(90.5f, 5.5f), 0.5f, false, Dt, context);
            if (steering.Status == RangeMoveStatus.Blocked) blocked = tick;
        }
        mover.Reset();

        // The second tick comes nearest, also for the new plan to the same waypoint.
        Assert.Equal(overPieces ? 2 + 2 * Patience : 0, blocked);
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
        PiecesWalk walk = Walk(pieces, context, follow: pool is null ? null : new() { Planning = new(new(20_000), pool) });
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
        PiecesWalk walk = Walk(pieces, context, speed: 0.0005f);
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
        PiecesWalk walk = Walk(pieces, context);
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

    [Fact]
    public void AMoverThatIsThrownBackHasTheTimeToWalkAgain()
    {
        using PathWorldLoader pieces = Field();
        using GroundMoveContext context = Ground();
        PiecesWalk walk = Walk(pieces, context, speed: 0.5f, straighten: true);
        walk.Go(400);
        NavPath route = Assert.IsType<NavPath>(walk.Mover.ActivePathForTests);

        walk.Body = At(10.5f, 5.5f) with { SpeedScale = 0.5f, Grounded = false };
        Assert.Equal(RangeMoveStatus.Suspended, walk.Tick().Status);
        walk.Body = At(10.5f, 5.5f) with { SpeedScale = 0.5f };

        // The way back alone takes longer than a mover may stand twice.
        Assert.All(walk.Go(3 * Patience), tick => Assert.Equal(RangeMoveStatus.Following, tick.Status));
        Assert.Same(route, walk.Mover.ActivePathForTests);
        Assert.Equal(RangeMoveStatus.InRange, walk.Go(1500)[^1].Status);
    }

    [Fact]
    public void AMoverThatOnlyTremblesGivesUp()
    {
        using PathWorldLoader pieces = Field();
        using GroundMoveContext context = Ground();
        var mover = new MoveToRange(pieces.Navigation);
        RangeMoveStatus status = default;
        for (int tick = 0; tick < 2 * TenSeconds && status != RangeMoveStatus.Blocked; tick++)
        {
            MoveState body = At(tick % 2 == 0 ? 5.9f : 5.85f, 5.5f) with { Grounded = tick % 3 != 0 };
            status = mover.Tick(body, Tuning, Target(90.5f, 5.5f), 0.5f, false, Dt, context).Status;
        }
        mover.Reset();

        Assert.Equal(RangeMoveStatus.Blocked, status);
    }

    [Theory]
    [InlineData(false, WaypointProgress.TicksOffLevel - 1)]
    [InlineData(false, WaypointProgress.TicksOffLevel)]
    [InlineData(true, WaypointProgress.TicksOffLevel - 1)]
    [InlineData(true, WaypointProgress.TicksOffLevel)]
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
        Assert.Equal(ticks < WaypointProgress.TicksOffLevel ? 0 : 1, count);
        if (last is { } stuck) Assert.Equal(unsure ? NavRouteAnswer.Unsure : NavRouteAnswer.No, stuck.Level);

        RangeSteering Tick(MoveState from) => mover.Tick(from, tight.Tuning, tight.Target, 0.5f, false, Dt, context);
        Vector2 Waypoint()
            => Assert.IsType<NavPath>(mover.ActivePathForTests).Waypoints[mover.ActiveWaypointIndexForTests].Position;
    }

    private static PathWorldLoader Field() => new PathWorldLoader(Whole, InOneSquare).LoadAll();

    private static PathWorldLoader Cut(TightFloor tight)
    {
        GroundNavigation whole = tight.Bake();
        return new PathWorldLoader(whole, PathWorldPlace.AtTheOrigin(whole.Footprint.Columns.Options)).LoadAll();
    }

    private static PiecesWalk Walk(PathWorldLoader pieces, GroundMoveContext context, float speed = 1f, bool straighten = false,
        PathFollowConfig? follow = null)
        => new(new MoveToRange(pieces.Navigation, follow, new RouteApproachOptions { StraightenRoutes = straighten }),
            At(5.5f, 5.5f) with { SpeedScale = speed }, Tuning, Target(90.5f, 5.5f), 0.5f, run: false, context);

    // Something that the map does not know keeps the body where it is.
    private static void Hold(PiecesWalk walk, int ticks)
    {
        MoveState place = walk.Body;
        for (int tick = 0; tick < ticks; tick++)
        {
            Assert.NotEqual(RangeMoveStatus.Blocked, walk.Tick().Status);
            walk.Body = place;
        }
    }
}
