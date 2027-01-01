using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Movement;
using KhaozEngine.Navigation;
using KhaozEngine.Tests.Movement.Fixtures;
using Xunit;
using static KhaozEngine.Tests.Movement.Fixtures.PiecesDrop;

namespace KhaozEngine.Tests.Movement;

/// <summary>A body that runs for an edge while its goal moves.</summary>
public sealed class ContactDropMovingGoalTests
{
    private static readonly RouteApproachOptions Stalls = new() { Stall = new(8, 0.01f) };
    private static readonly PathFollowConfig Strict = new() { GoalRetargetTolerance = 0.1f };

    private static PathFollowConfig Sliced(int quota, PathPlanWorkspaces pool, PathQueryBudget? budget = null,
        float tolerance = 0.1f)
        => new() { GoalRetargetTolerance = tolerance, Planning = new(new(quota), pool), Budget = budget ?? PathQueryBudget.Default };

    [Theory]
    [InlineData(1, false)]
    [InlineData(5, false)]
    [InlineData(30, false)]
    [InlineData(1, true)]
    [InlineData(5, true)]
    [InlineData(30, true)]
    public void AGoalThatMovesAllTheTimeTurnsNobodyRoundBeforeTheSameEdge(int every, bool overPieces)
    {
        using var scene = new PiecesDrop(cut: 3);
        PiecesWalk walk = scene.Walk(overPieces ? scene.Pieces.Navigation : scene.Whole, Stalls, Strict);
        float farthest = walk.Feet.X;
        List<WalkTick> ticks = walk.Go(240, tick =>
        {
            if (tick % every == 0)
                walk.Target = ReachTarget.Point(new(1.25f, Tuning.CapsuleHalfHeight, tick / every % 2 == 0 ? 0.5f : 0f));
            Assert.True(walk.Feet.X >= farthest - 0.001f, $"Turned round at {walk.Feet} on tick {tick}.");
            farthest = walk.Feet.X;
            if (walk.Body.Grounded && walk.Feet.Y < 1f) walk.Target = Floor;
        });
        Assert.Equal(RangeMoveStatus.InRange, ticks[^1].Status);
        Assert.Equal(0f, walk.Feet.Y, 3);
        Assert.Equal(0UL, scene.Pieces.OldBlocks.drops);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AGoalThatMovesBackToTheLedgeTurnsTheRunRoundUntilTheBodyFalls(bool overPieces)
    {
        using var scene = new PiecesDrop(cut: 3);
        GroundNavigation map = overPieces ? scene.Pieces.Navigation : scene.Whole;
        int leaves = IntoTheAir(scene.Walk(map, Stalls, Strict)), beyond = 0;
        for (int at = 1; at < leaves; at++)
        {
            PiecesWalk walk = scene.Walk(map, Stalls, Strict);
            for (int tick = 0; tick < at; tick++) walk.Tick();
            if (map.Map.WayBack(walk.Feet) is not null) beyond++;
            walk.Target = Ledge;
            Assert.Equal(RangeMoveStatus.InRange, walk.Go(240)[^1].Status);
            Assert.Equal(4f, walk.Feet.Y, 3);
        }
        Assert.InRange(beyond, 1, leaves);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AGoalBeyondAnotherEdgeTurnsTheRunRoundLikeANewMover(bool overPieces)
    {
        using var scene = new EdgeScene(LedgeShape.OuterCorner, drops: true);
        GroundNavigation map = overPieces ? scene.Pieces.Navigation : scene.Whole;
        MoveState body = Assert.NotNull(scene.Settled(-0.875f, -0.875f));
        Vector3 before = new(1.125f, 0f, -0.875f), after = new(-0.875f, 0f, 1.125f);
        int turned = 0;
        for (int at = 1; at < 60; at++)
        {
            PiecesWalk walk = scene.Walk(map, body, before, Stalls, Strict), other = scene.Walk(map, body, after, Stalls, Strict);
            for (int tick = 0; tick < at; tick++) walk.Tick();
            if (!walk.Body.Grounded) break;
            other.Body = walk.Body;
            walk.Target = other.Target;
            List<WalkTick> ticks = walk.Go(240);
            Assert.Equal(RangeMoveStatus.InRange, ticks[^1].Status);
            if (map.Map.WayBack(other.Feet) is null) continue;
            turned++;
            PiecesWalk.Same(other.Go(240), ticks);
        }
        Assert.InRange(turned, 1, 59);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NobodyFallsForAGoalThatRoseToADeckOverItsLanding(bool overPieces)
    {
        using var scene = new EdgeScene(LedgeShape.InnerCorner, drops: true, bridged: true);
        GroundNavigation map = overPieces ? scene.Pieces.Navigation : scene.Whole;
        using var pool = map.CreatePlanningWorkspaces(1, PathQueryBudget.Default);
        var below = new Vector3(1.125f, 0f, 0.625f);
        PiecesWalk walk = scene.Walk(map, Assert.NotNull(scene.Settled(-0.375f, 0.625f)), below, Stalls, Sliced(200, pool));
        TickUntil(walk, tick => tick.Status == RangeMoveStatus.Dropping);
        walk.Target = ReachTarget.Point(below + new Vector3(0f, EdgeScene.Top + scene.Tuning.CapsuleHalfHeight, 0f));
        TickUntil(walk, tick =>
        {
            Assert.True(walk.Body.Grounded && walk.Feet.Y > EdgeScene.Top - 0.1f, $"Fell to {walk.Feet}.");
            return tick.Status == RangeMoveStatus.InRange;
        });
    }

    private static void TickUntil(PiecesWalk walk, Func<WalkTick, bool> reached)
    {
        for (int tick = 0; tick < 300; tick++)
            if (reached(walk.Tick())) return;
        Assert.Fail($"Not reached in 300 ticks, the body is at {walk.Feet}.");
    }

    private static Vector3 BesideTheFence => new(1.125f, 0f, -0.375f);

    private static Vector3 BehindTheFence => new(1.125f, 0f, 0.625f);

    private static Vector3 OnTheLedge => new(-0.875f, EdgeScene.Top, -0.875f);

    [Theory]
    [InlineData(100, false, false, 0)]
    [InlineData(100, true, false, 0)]
    [InlineData(100, false, false, 5)]
    [InlineData(400, false, true, 0)]
    [InlineData(400, true, true, 5)]
    public void NobodyFallsForAGoalThatIsOnItsWayBackUp(int quota, bool overPieces, bool sharesItsPool, int stairs)
    {
        using var scene = new EdgeScene(LedgeShape.Straight, drops: true, fenced: true);
        GroundNavigation map = overPieces ? scene.Pieces.Navigation : scene.Whole;
        using var pool = map.CreatePlanningWorkspaces(1, PathQueryBudget.Default);
        PathFollowConfig follow = Sliced(quota, pool);
        MoveState body = Assert.NotNull(scene.Settled(-0.375f, -0.375f));
        bool left = false, waited = false;
        int turns = 0;
        float last = body.Position.X;
        PiecesWalk ahead = scene.Walk(map, body, BesideTheFence, Stalls, follow);
        TickUntil(ahead, _ =>
        {
            if (ahead.Body.Grounded) last = ahead.Feet.X;
            return !ahead.Body.Grounded;
        });
        ahead.Mover.Reset();
        // Right before the step off the ledge its goal goes behind the fence, which costs a question there. The goal turns
        // back on each tick until that step, also on the one that brings the answer.
        for (; !left; turns++)
        {
            Assert.InRange(turns, 0, 200);
            PiecesWalk walk = scene.Walk(map, body, BesideTheFence, Stalls, follow);
            PiecesWalk other = scene.Walk(map, body, BehindTheFence, Stalls, follow);
            bool behind = false;
            WalkTick at = default;
            for (int tick = 0; tick < 700 && !left && at.Status != RangeMoveStatus.InRange; tick++)
            {
                float up = tick < turns ? 0f : stairs == 0 ? 1f : Math.Min(1f, (tick - turns + 1f) / stairs);
                walk.Target = At(Vector3.Lerp(behind ? BehindTheFence : BesideTheFence, OnTheLedge, up));
                at = walk.Tick();
                if (sharesItsPool) other.Tick();
                behind |= walk.Feet.X >= last - 0.001f;
                waited |= behind && walk.Mover.PlanningPending && tick == turns;
                left = !walk.Body.Grounded;
                Assert.False(left && tick >= turns, $"Fell on tick {tick} for a goal that turned back on tick {turns}.");
            }
            Assert.True(left || at.Status == RangeMoveStatus.InRange, $"Ended with {at} after turn {turns}.");
            walk.Mover.Reset();
            other.Mover.Reset();
        }
        Assert.True(waited);

        ReachTarget At(Vector3 feet) => ReachTarget.Point(feet + Vector3.UnitY * scene.Tuning.CapsuleHalfHeight);
    }

    [Theory]
    [InlineData(-0.1f, -0.1f)]
    [InlineData(-0.1f, -0.24f)]
    [InlineData(0.05f, -0.24f)]
    [InlineData(0.05f, -0.4f)]
    [InlineData(-0.6f, 0f)]
    public void ABodyThatIsPushedWhileItsRunWaitsStillArrives(float x, float aside)
    {
        using var scene = new EdgeScene(LedgeShape.Straight, drops: true, fenced: true);
        using var pool = scene.Whole.CreatePlanningWorkspaces(1, PathQueryBudget.Default);
        PiecesWalk walk = scene.Walk(scene.Whole, Assert.NotNull(scene.Settled(-0.375f, -0.375f)), BesideTheFence, Stalls,
            Sliced(20, pool));
        TickUntil(walk, tick => tick.Status == RangeMoveStatus.Dropping);
        walk.Target = ReachTarget.Point(BehindTheFence + Vector3.UnitY * scene.Tuning.CapsuleHalfHeight);
        TickUntil(walk, _ => walk.Mover.PlanningPending);
        walk.Body = Assert.NotNull(scene.Settled(x, walk.Feet.Z + aside));
        Assert.Equal(RangeMoveStatus.InRange, walk.Go(600)[^1].Status);
    }

    [Theory]
    [InlineData(20, false, -0.25f, NavPathStatus.Complete)]
    [InlineData(20, true, -0.25f, NavPathStatus.Complete)]
    [InlineData(20, false, -1.25f, NavPathStatus.Complete)]
    [InlineData(200, true, -1.25f, NavPathStatus.Complete)]
    [InlineData(20, false, -0.25f, NavPathStatus.Partial)]
    [InlineData(20, true, -0.25f, NavPathStatus.Partial)]
    public void AGoalThatWalksOnBelowTheEdgeCostsNoQuestion(int quota, bool overPieces, float from, NavPathStatus route)
    {
        using var scene = new PiecesDrop(cut: 3);
        GroundNavigation map = overPieces ? scene.Pieces.Navigation : scene.Whole;
        using var pool = map.CreatePlanningWorkspaces(1, PathQueryBudget.Default);
        PiecesWalk walk = scene.From(new(from, 4f, 0f), map, Stalls, Sliced(quota, pool, Finds(route)));
        bool planned = false;
        for (int tick = 0; walk.Feet.Y > 1f; tick++)
        {
            walk.Target = ReachTarget.Point(new(1.25f, Tuning.CapsuleHalfHeight, 0.5f - Math.Abs(tick % 20 - 10) * 0.1f));
            walk.Tick();
            Assert.False(planned && walk.Mover.PlanningPending, $"Asked again on tick {tick}.");
            Assert.InRange(tick, 0, 200);
            if (planned || walk.Mover.PlanningPending) continue;
            Assert.Equal(route, walk.Mover.ActivePathForTests!.Status);
            planned = true;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NobodyFallsOnARouteThatEndsShortOfAGoalThatWentBackUp(bool overPieces)
    {
        using var scene = new PiecesDrop(cut: 3);
        GroundNavigation map = overPieces ? scene.Pieces.Navigation : scene.Whole;
        using var pool = map.CreatePlanningWorkspaces(1, PathQueryBudget.Default);
        int leaves = Falls(int.MaxValue);
        Assert.InRange(leaves, 1, 200);
        for (int turn = 0; turn <= leaves; turn++) Assert.Equal(-1, Falls(turn));

        int Falls(int turn)
        {
            PiecesWalk walk = scene.From(Above, map, Stalls, Sliced(20, pool, Finds(NavPathStatus.Partial)));
            for (int tick = 0; tick < Math.Min(turn, 200) + 200; tick++)
            {
                walk.Target = tick < turn ? Floor : Ledge;
                walk.Tick();
                if (!walk.Body.Grounded) return tick;
            }
            walk.Mover.Reset();
            return -1;
        }
    }

    /// <summary>What a search may cost that finds such a route from the ledge to the floor.</summary>
    private static PathQueryBudget Finds(NavPathStatus route)
        => route == NavPathStatus.Partial ? PathQueryBudget.Default with { MaxExpandedNodes = 10 } : PathQueryBudget.Default;

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void AGoalThatNoStraightWalkReachesCostsARunOneQuestion(bool overPieces, bool pushed)
    {
        using var scene = new EdgeScene(LedgeShape.Straight, drops: true, fenced: true);
        GroundNavigation map = overPieces ? scene.Pieces.Navigation : scene.Whole;
        using var pool = map.CreatePlanningWorkspaces(1, PathQueryBudget.Default);
        PiecesWalk walk = scene.Walk(map, Assert.NotNull(scene.Settled(-0.375f, -0.375f)), BesideTheFence, Stalls,
            Sliced(20, pool));
        TickUntil(walk, tick => tick.Status == RangeMoveStatus.Dropping);
        int questions = 0;
        bool pending = false;
        for (int tick = 0; walk.Feet.Y > 1f; tick++)
        {
            walk.Target = ReachTarget.Point(BehindTheFence + new Vector3(0f, scene.Tuning.CapsuleHalfHeight, tick % 2 * 0.25f));
            walk.Tick();
            if (walk.Mover.PlanningPending && !pending)
            {
                questions++;
                if (pushed) walk.Body = Assert.NotNull(scene.Settled(-0.1f, walk.Feet.Z));
            }
            pending = walk.Mover.PlanningPending;
            Assert.InRange(tick, 0, 300);
        }
        Assert.Equal(1, questions);
        Assert.Equal(RangeMoveStatus.InRange, walk.Go(300)[^1].Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AGoalThatTheEndOfTheRouteStillReachesCostsNoQuestion(bool overPieces)
    {
        using var scene = new EdgeScene(LedgeShape.Straight, drops: true, fenced: true);
        GroundNavigation map = overPieces ? scene.Pieces.Navigation : scene.Whole;
        using var pool = map.CreatePlanningWorkspaces(1, PathQueryBudget.Default);
        var goal = BesideTheFence + Vector3.UnitY * scene.Tuning.CapsuleHalfHeight;
        var mover = new MoveToRange(map, Sliced(20, pool), Stalls);
        var walk = new PiecesWalk(mover, Assert.NotNull(scene.Settled(-0.375f, -0.375f)), scene.Tuning,
            ReachTarget.Point(goal), 0.6f, run: false, scene.Context);
        TickUntil(walk, tick => tick.Status == RangeMoveStatus.Dropping);
        // As far towards the cliff as no body could follow from the end of the route.
        walk.Target = ReachTarget.Point(goal - 0.3f * Vector3.UnitX);
        TickUntil(walk, _ =>
        {
            Assert.False(mover.PlanningPending);
            return !walk.Body.Grounded;
        });
    }

    [Theory]
    [InlineData(20, false)]
    [InlineData(20, true)]
    [InlineData(200, false)]
    public void AGoalThatGoesBackUpIsAskedAboutAtOnce(int quota, bool overPieces)
    {
        using var scene = new PiecesDrop(cut: 3);
        GroundNavigation map = overPieces ? scene.Pieces.Navigation : scene.Whole;
        using var pool = map.CreatePlanningWorkspaces(1, PathQueryBudget.Default);
        for (int at = 0; ; at++)
        {
            PiecesWalk walk = scene.From(Above, map, Stalls, Sliced(quota, pool)), atOnce = scene.From(Above, map, Stalls, Strict);
            if (!Runs(walk) | !Runs(atOnce))
            {
                Assert.InRange(at, 3, 50);
                walk.Mover.Reset();
                break;
            }
            walk.Target = atOnce.Target = Ledge;
            float from = walk.Feet.X;
            int waits = 0;
            List<WalkTick> ticks = walk.Go(300, _ =>
            {
                Assert.True(walk.Feet.X <= from + 0.001f, $"Went on to {walk.Feet} from {from} after {at} ticks of its run.");
                if (walk.Mover.PlanningPending) waits++;
            });
            Assert.Equal(RangeMoveStatus.InRange, ticks[^1].Status);
            Assert.InRange(ticks.Count, 1, atOnce.Go(300).Count + waits);

            bool Runs(PiecesWalk one)
            {
                TickUntil(one, tick => tick.Status == RangeMoveStatus.Dropping);
                for (int tick = 0; tick < at; tick++) one.Tick();
                return one.Body.Grounded;
            }
        }
    }

    [Fact]
    public void AGoalThatStaysWithinTheToleranceCostsNoQuestion()
    {
        using var scene = new EdgeScene(LedgeShape.Straight, drops: true, fenced: true);
        using var pool = scene.Whole.CreatePlanningWorkspaces(1, PathQueryBudget.Default);
        PiecesWalk walk = scene.Walk(scene.Whole, Assert.NotNull(scene.Settled(-0.375f, -0.375f)), BesideTheFence, Stalls,
            Sliced(20, pool, tolerance: 1.5f));
        TickUntil(walk, tick => tick.Status == RangeMoveStatus.Dropping);
        // No straight walk leads there from the end of the route.
        walk.Target = ReachTarget.Point(BehindTheFence + Vector3.UnitY * scene.Tuning.CapsuleHalfHeight);
        TickUntil(walk, _ =>
        {
            Assert.False(walk.Mover.PlanningPending);
            return !walk.Body.Grounded;
        });
    }

    [Fact]
    public void AFollowerWhoseOwnerDoesNotCheckAsksInFrontOfTheDrop()
    {
        using var scene = new PiecesDrop(cut: 3);
        using var pool = scene.Whole.CreatePlanningWorkspaces(1, PathQueryBudget.Default);
        var follower = new PathFollower(scene.Whole.Planner, Sliced(20, pool));
        PathFollowOutput route = follower.Tick(new(-1.25f, 4f, 0f), Around(0f), Tuning.CapsuleRadius, PiecesWalk.Dt);
        for (int tick = 0; tick < 200 && follower.PlanningPending; tick++)
            route = follower.Tick(new(-1.25f, 4f, 0f), Around(0f), Tuning.CapsuleRadius, PiecesWalk.Dt);
        Assert.Equal(PathFollowState.Following, route.State);
        route = follower.Tick(Above, Around(0.5f), Tuning.CapsuleRadius, PiecesWalk.Dt);
        Assert.Equal(PathFollowState.WaitingForPath, route.State);
        Assert.True(follower.PlanningPending);

        static NavGoalRegion Around(float z) => new(new(1.25f, 0f, z), 0.01f, at => Vector3.Distance(at, new(1.25f, 0f, z)) < 0.01f);
    }
}
