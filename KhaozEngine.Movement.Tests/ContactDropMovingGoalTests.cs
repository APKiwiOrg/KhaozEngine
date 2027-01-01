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
    [InlineData(20)]
    [InlineData(200)]
    public void ARunGoesOnWhileTheQuestionAboutItsGoalTakesSeveralTicks(int quota)
    {
        using var scene = new PiecesDrop(cut: 3);
        using var pool = scene.Whole.CreatePlanningWorkspaces(1, PathQueryBudget.Default);
        var follow = new PathFollowConfig { GoalRetargetTolerance = 0.1f, Planning = new(new(quota), pool) };
        PiecesWalk walk = scene.Walk(scene.Whole, Stalls, follow);
        float farthest = walk.Feet.X;
        bool ran = false;
        int down = 0;
        List<WalkTick> ticks = walk.Go(600, tick =>
        {
            ran |= tick > 0 && walk.Mover.ActivePathForTests is not null && walk.Feet.X > -0.2f;
            if (ran && walk.Body.Grounded && walk.Feet.Y > 1f)
                walk.Target = ReachTarget.Point(new(1.25f, Tuning.CapsuleHalfHeight, tick % 2 == 0 ? 0.5f : 0f));
            else if (walk.Feet.Y < 1f) walk.Target = Floor;
            if (down == 0 && walk.Body.Grounded && walk.Feet.Y < 1f) down = tick;
            Assert.True(walk.Feet.X >= farthest - 0.001f, $"Turned round at {walk.Feet} on tick {tick}.");
            farthest = walk.Feet.X;
        });
        Assert.True(ran);
        Assert.Equal(RangeMoveStatus.InRange, ticks[^1].Status);
        Assert.Equal(RangeMoveStatus.Following, ticks[down].Status);
    }
}
