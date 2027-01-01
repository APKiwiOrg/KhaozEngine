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
    [InlineData(20, false, false)]
    [InlineData(20, true, false)]
    [InlineData(200, false, false)]
    [InlineData(200, false, true)]
    [InlineData(200, true, true)]
    public void NobodyLeavesTheGroundWhileTheQuestionAboutANewGoalIsOpen(int quota, bool overPieces, bool sharesItsPool)
    {
        using var scene = new PiecesDrop(cut: 3);
        GroundNavigation map = overPieces ? scene.Pieces.Navigation : scene.Whole;
        using var pool = map.CreatePlanningWorkspaces(1, PathQueryBudget.Default);
        var follow = new PathFollowConfig { GoalRetargetTolerance = 0.1f, Planning = new(new(quota), pool) };
        ReachTarget besideIt = ReachTarget.Point(new(1.25f, Tuning.CapsuleHalfHeight, 0.5f));
        int steps = 0;
        for (bool inTheAir = false; !inTheAir; steps++)
            foreach (bool back in new[] { true, false })
            {
                PiecesWalk walk = scene.From(Above, map, Stalls, follow), other = scene.Walk(map, Stalls, follow);
                while (walk.Tick().Status != RangeMoveStatus.Dropping) Share();
                for (int step = 0; step < steps; step++) walk.Tick();
                if (inTheAir = !walk.Body.Grounded) break;
                walk.Target = back ? Ledge : besideIt;
                bool asked = false;
                var ticks = new List<WalkTick>();
                while (ticks.Count < 600 && (ticks.Count == 0 || ticks[^1].Status != RangeMoveStatus.InRange))
                {
                    Vector3 before = walk.Feet;
                    ticks.Add(walk.Tick());
                    Share();
                    if (walk.Mover.PlanningPending)
                    {
                        asked = true;
                        Assert.Equal(before, walk.Feet);
                    }
                    Assert.True(asked || walk.Body.Grounded, $"Left without an answer after {steps} steps.");
                    Assert.True(walk.Feet.Y > 3.5f || !back, $"Fell after {steps} steps.");
                    Assert.True(walk.Feet.X >= before.X - 0.001f || back, $"Turned round after {steps} steps.");
                }
                Assert.Equal(RangeMoveStatus.InRange, ticks[^1].Status);
                walk.Mover.Reset();
                other.Mover.Reset();

                void Share()
                {
                    if (sharesItsPool) other.Tick();
                }
            }
        Assert.InRange(steps, 4, 20);
    }

    [Theory]
    [InlineData(-0.1f, 0.1f)]
    [InlineData(-0.1f, 0.24f)]
    [InlineData(0.05f, 0.24f)]
    [InlineData(0.05f, 0.4f)]
    [InlineData(-0.6f, 0f)]
    public void ABodyThatIsPushedWhileItsRunWaitsStillArrives(float x, float z)
    {
        using var scene = new PiecesDrop(cut: 3);
        using var pool = scene.Whole.CreatePlanningWorkspaces(1, PathQueryBudget.Default);
        PiecesWalk walk = scene.From(Above, scene.Whole, Stalls,
            new() { GoalRetargetTolerance = 0.1f, Planning = new(new(20), pool) });
        while (walk.Tick().Status != RangeMoveStatus.Dropping) { }
        walk.Target = ReachTarget.Point(new(1.25f, Tuning.CapsuleHalfHeight, 0.5f));
        while (!walk.Mover.PlanningPending) walk.Tick();
        walk.Body = Standing(new(x, 4f, z));
        Assert.Equal(RangeMoveStatus.InRange, walk.Go(600)[^1].Status);
    }

    [Theory]
    [InlineData(20, false)]
    [InlineData(200, false)]
    [InlineData(200, true)]
    public void AGoalThatMovesAllTheTimeCostsARunOneQuestion(int quota, bool overPieces)
    {
        using var scene = new PiecesDrop(cut: 3);
        GroundNavigation map = overPieces ? scene.Pieces.Navigation : scene.Whole;
        using var pool = map.CreatePlanningWorkspaces(1, PathQueryBudget.Default);
        PiecesWalk walk = scene.From(Above, map, Stalls,
            new() { GoalRetargetTolerance = 0.1f, Planning = new(new(quota), pool) });
        while (walk.Tick().Status != RangeMoveStatus.Dropping) { }
        int questions = 0;
        bool pending = false;
        for (int tick = 0; walk.Body.Grounded; tick++)
        {
            walk.Target = ReachTarget.Point(new(1.25f, Tuning.CapsuleHalfHeight, tick % 2 == 0 ? 0.5f : 0f));
            walk.Tick();
            if (walk.Mover.PlanningPending && !pending) questions++;
            pending = walk.Mover.PlanningPending;
            Assert.InRange(tick, 0, 200);
        }
        Assert.Equal(1, questions);
    }
}
