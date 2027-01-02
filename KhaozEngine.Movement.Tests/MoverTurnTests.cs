using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Movement;
using KhaozEngine.Navigation;
using KhaozEngine.Tests.Movement.Fixtures;
using Xunit;
using static KhaozEngine.Tests.Movement.Fixtures.PiecesField;

namespace KhaozEngine.Tests.Movement;

/// <summary>Movers of a server, which wait for their turn to plan.</summary>
public sealed class MoverTurnTests
{
    private const int Starts = PlanningTurns.Places;

    // Longer than the two times of three seconds after which a mover that comes no nearer gives up.
    private const int LongWait = 200;

    private static readonly GroundNavigation Field = SegmentAdmissionFixture.Flat(128, 64, Tuning.CapsuleRadius);

    private static PathWorldLoader Load() => new PathWorldLoader(Field, InOneSquare).LoadAll();

    private static PiecesWalk Walk(TurnServer server, GroundNavigation map, GroundMoveContext context, RouteApproachOptions? options = null, int quota = int.MaxValue)
        => new(new MoveToRange(map, server.Follow(quota), options ?? RouteApproachOptions.Default), At(5.5f, 5.5f), Tuning, Target(40.5f, 5.5f), 0.5f, run: false, context);

    private static WalkTick Tick(TurnServer server, PiecesWalk walk)
    {
        server.BeginTick();
        return walk.Tick();
    }

    private static Vector2 End(PiecesWalk walk) => Assert.IsType<NavPath>(walk.Mover.ActivePathForTests).Waypoints[^1].Position;

    private static void Arrives(TurnServer server, PiecesWalk walk, int ticks = 1_500)
    {
        RangeMoveStatus last = default;
        for (int tick = 0; tick < ticks && last != RangeMoveStatus.InRange; tick++) last = Tick(server, walk).Status;
        Assert.Equal(RangeMoveStatus.InRange, last);
        Assert.Equal(0, server.AskedAgain);
    }

    // An edit ends its route, so it stands. Another goal does not, and there something holds the body on its way.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AMoverThatWaitsLongIsNotStuckAndPlansInItsTurnForItsGoalAsItIsThen(bool stands)
    {
        using PathWorldLoader pieces = Load();
        using GroundMoveContext context = Ground();
        using var server = new TurnServer();
        PiecesWalk walk = Walk(server, pieces.Navigation, context, new() { Stall = new(30, 0.02f) });
        for (int tick = 0; tick < 30; tick++) Assert.Equal(RangeMoveStatus.Following, Tick(server, walk).Status);
        MoveState place = walk.Body;
        server.Join(LongWait * Starts);
        if (stands) Assert.Equal(0u, pieces.Edit(pieces.BlockAt(walk.Feet)).reason);
        else walk.Target = Target(40.5f, 15.5f);

        int waited = 0;
        for (; Tick(server, walk).Status is var status && walk.Mover.PlanningWait == PlanningWait.Turn; waited++)
        {
            Assert.Equal(stands ? RangeMoveStatus.WaitingForPath : RangeMoveStatus.Following, status);
            Assert.True(walk.Mover.PlanningPending);
            walk.Body = place;
            if (waited == 0) server.Join(LongWait * Starts);
            if (waited == LongWait / 2) walk.Target = Target(40.5f, 25.5f);
        }

        Assert.Equal(LongWait, waited);
        Assert.InRange(server.Others, (LongWait - 1) * Starts, LongWait * Starts);
        Assert.Equal(new(40.5f, 25.5f), End(walk));
        Arrives(server, walk);
    }

    // The ground that the map does not know ends here, and the goal moves behind the body. So it stands until its turn.
    [Fact]
    public void AMoverWhoseNextStepIsRefusedIsNotBlockedWhileItWaitsForAnotherRoute()
    {
        using PathWorldLoader pieces = Load();
        using var context = new GroundMoveContext((x, _) => x < 11f ? 0f : -5f);
        using var server = new TurnServer();
        PiecesWalk walk = Walk(server, pieces.Navigation, context, new() { Stall = new(30, 0.02f) });
        for (float x = -1f; walk.Feet.X - x > 0.001f; Tick(server, walk)) x = walk.Feet.X;
        Assert.InRange(walk.Feet.X, 10f, 11f);

        server.Join(60 * Starts);
        walk.Target = Target(5.5f, 15.5f);
        int waited = 0;
        for (int tick = 0; tick < 100 && (waited == 0 || walk.Mover.PlanningWait == PlanningWait.Turn); tick++)
        {
            Assert.Equal(RangeMoveStatus.Following, Tick(server, walk).Status);
            if (walk.Mover.PlanningWait == PlanningWait.Turn) waited++;
        }

        Assert.InRange(waited, 31, 60);
        Arrives(server, walk);
    }

    // The ground that the map does not know ends here, so the straight route is refused and a raw one is due.
    [Fact]
    public void AMoverWhoseStraightRouteIsRefusedWhileItWaitsKeepsItsNumber()
    {
        using PathWorldLoader pieces = Load();
        using var context = new GroundMoveContext((x, _) => x < 10.5f ? 0f : -5f);
        using var server = new TurnServer();
        PiecesWalk walk = Walk(server, pieces.Navigation, context, new() { StraightenRoutes = true });
        for (int tick = 0; tick < 16; tick++) Assert.Equal(RangeMoveStatus.Following, Tick(server, walk).Status);

        ExpectStartBeforeThoseWhoAskedLater(server, walk, keeps: true, tick =>
        {
            if (tick == 0) walk.Target = Target(40.5f, 15.5f);
        });
        Assert.Null(walk.Mover.Straightener!.LastStraightened);
    }

    [Theory]
    [InlineData("nothing", true)]
    [InlineData("the target moves", true)]
    [InlineData("the rank", true)]
    [InlineData("a reset", false)]
    [InlineData("another range", false)]
    [InlineData("it arrives on the way", false)]
    public void OnlyANewOrderGivesTheNumberUp(string what, bool keeps)
    {
        using PathWorldLoader pieces = Load();
        using GroundMoveContext context = Ground();
        using var server = new TurnServer();
        PiecesWalk walk = Walk(server, pieces.Navigation, context);
        float range = 0.5f;

        ExpectStartBeforeThoseWhoAskedLater(server, walk, keeps, tick =>
        {
            if (tick != 3) return;
            switch (what)
            {
                case "the target moves": walk.Target = Target(50.5f, 25.5f); break;
                case "the rank":
                    walk.Mover.PlanningRank = PlanningRank.Far;
                    walk.Mover.PlanningRank = PlanningRank.Near;
                    break;
                case "a reset": walk.Mover.Reset(); break;
                case "another range": range = 0.75f; break;
                case "it arrives on the way":
                    Assert.Equal(RangeMoveStatus.InRange, walk.Mover.Tick(walk.Body, Tuning, Target(walk.Feet.X, walk.Feet.Z), range, false, PiecesWalk.Dt, context).Status);
                    break;
            }
        }, () => walk.Mover.Tick(walk.Body, Tuning, walk.Target, range, false, PiecesWalk.Dt, context).Status);
    }

    // Half of the others ask before the mover and half after it. What happens to it does so while the first ones start.
    private static void ExpectStartBeforeThoseWhoAskedLater(TurnServer server, PiecesWalk walk, bool keeps, Action<int> happens, Func<RangeMoveStatus>? steer = null)
    {
        const int ahead = 40;
        server.Join(ahead * Starts);
        int waited = 0;
        for (; waited < 4 * ahead; waited++)
        {
            happens(waited);
            server.BeginTick();
            RangeMoveStatus status = steer is null ? walk.Tick().Status : steer();
            Assert.NotEqual(RangeMoveStatus.Blocked, status);
            if (walk.Mover.PlanningWait != PlanningWait.Turn) break;
            if (waited == 0) server.Join(ahead * Starts);
        }

        Assert.Equal(keeps ? ahead : 2 * ahead, waited);
        Assert.Equal(0, server.AskedAgain);
    }

    [Fact]
    public void AFarMoverTakesEveryFourthStart()
    {
        using PathWorldLoader pieces = Load();
        using GroundMoveContext context = Ground();
        foreach ((PlanningRank rank, int expected) in new[] { (PlanningRank.Near, 10), (PlanningRank.Far, 1) })
        {
            using var server = new TurnServer();
            PiecesWalk walk = Walk(server, pieces.Navigation, context);
            walk.Mover.PlanningRank = rank;
            server.Join(10 * Starts);
            int waited = 0;
            while (Tick(server, walk).Status == RangeMoveStatus.WaitingForPath) waited++;
            Assert.Equal((rank, expected), (walk.Mover.PlanningRank, waited));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TwoHundredMoversBesideAnEditStartSixteenInATickWhoeverAsksFirst(bool edit)
    {
        int[] starts = Crowd(edit, backwards: false);

        Assert.Equal(starts, Crowd(edit, backwards: false));
        Assert.Equal(starts, Crowd(edit, backwards: true));
        Assert.All(starts.CountBy(tick => tick), tick => Assert.InRange(tick.Value, 1, Starts));
        // The table of the rule gives the last of 200 near ones 12 ticks.
        Assert.Equal((0, 12), (starts.Min(), starts.Max()));
    }

    // The ticks after the edit, or after all goals moved, in which the movers got their new route, in the order of asking.
    private static int[] Crowd(bool edit, bool backwards)
    {
        using PathWorldLoader pieces = Load();
        using GroundMoveContext context = Ground();
        using var server = new TurnServer();
        PiecesWalk[] walks = [.. Enumerable.Range(0, 200).Select(i =>
        {
            float x = 20.5f + i % 20, z = 20.5f + i / 20;
            return new PiecesWalk(new MoveToRange(pieces.Navigation, server.Follow()), At(x, z), Tuning, Target(x + 10f, z), 0.5f, run: false, context);
        })];
        if (backwards) Array.Reverse(walks);
        for (int tick = 0; tick < 30; tick++)
        {
            server.BeginTick();
            foreach (PiecesWalk walk in walks) walk.Tick();
        }
        NavPath?[] before = [.. walks.Select(walk => walk.Mover.ActivePathForTests)];
        Assert.DoesNotContain(null, before);
        if (edit) Assert.Equal(0u, pieces.Edit(new(0, 0)).reason);
        else foreach (PiecesWalk walk in walks) walk.Target = Target(walk.Feet.X + 10f, walk.Feet.Z + 5f);

        var starts = new int[walks.Length];
        Array.Fill(starts, -1);
        for (int tick = 0; starts.Contains(-1); tick++)
        {
            Assert.InRange(tick, 0, 50);
            server.BeginTick();
            for (int i = 0; i < walks.Length; i++)
            {
                RangeMoveStatus status = walks[i].Tick().Status;
                if (starts[i] >= 0) continue;
                if (walks[i].Mover.ActivePathForTests is { } route && !ReferenceEquals(route, before[i])) starts[i] = tick;
                else Assert.Equal(edit ? RangeMoveStatus.WaitingForPath : RangeMoveStatus.Following, status);
            }
        }
        Assert.Equal(0, server.AskedAgain);
        foreach (PiecesWalk walk in walks) walk.Mover.Reset();
        return starts;
    }

    // Its search takes several ticks, and the edit comes between two of them.
    [Fact]
    public void AMoverWhoseSearchAnEditBrokeGoesBeforeThoseWhoAskedLaterAndAsksForItsGoalAsItIsThen()
    {
        using PathWorldLoader pieces = Load();
        using GroundMoveContext context = Ground();
        using var server = new TurnServer();
        PiecesWalk walk = Walk(server, pieces.Navigation, context, quota: 400);
        for (int tick = 0; tick < 3; tick++) Assert.Equal(RangeMoveStatus.WaitingForPath, Tick(server, walk).Status);
        Assert.Equal(PlanningWait.None, walk.Mover.PlanningWait);
        server.Join(10 * Starts);

        Assert.Equal(0u, pieces.Edit(new(0, 0)).reason);
        Tick(server, walk);
        Assert.Equal(PlanningWait.Turn, walk.Mover.PlanningWait);
        walk.Target = Target(40.5f, 15.5f);
        Tick(server, walk);
        Assert.Equal(PlanningWait.None, walk.Mover.PlanningWait);
        for (int tick = 0; tick < 500 && walk.Mover.ActivePathForTests is null; tick++) Tick(server, walk);

        Assert.Equal(new(40.5f, 15.5f), End(walk));
        Arrives(server, walk);
    }

    [Fact]
    public void AMoverThatWasInTheAirDuringItsSearchAsksForItsGoalAsItIsThen()
    {
        using PathWorldLoader pieces = Load();
        using GroundMoveContext context = Ground();
        using var server = new TurnServer();
        PiecesWalk walk = Walk(server, pieces.Navigation, context, quota: 400);
        for (int tick = 0; tick < 3; tick++) Assert.Equal(RangeMoveStatus.WaitingForPath, Tick(server, walk).Status);
        MoveState ground = walk.Body;
        walk.Body = ground with { Grounded = false };
        for (int tick = 0; tick < 5; tick++)
        {
            server.BeginTick();
            Assert.Equal(RangeMoveStatus.Suspended, walk.Steer().Status);
        }

        walk.Body = ground;
        walk.Target = Target(40.5f, 25.5f);
        for (int tick = 0; tick < 500 && walk.Mover.ActivePathForTests is null; tick++) Tick(server, walk);

        Assert.Equal(new(40.5f, 25.5f), End(walk));
        Arrives(server, walk);
    }

    // At the end of its route it asks before its cooldown is over, and something moves it while it searches.
    [Fact]
    public void AMoverWhoseFinishedRouteBeginsElsewhereWaitsForAnotherTurn()
    {
        using PathWorldLoader pieces = Load();
        using GroundMoveContext context = Ground();
        using var server = new TurnServer();
        var walk = new PiecesWalk(new MoveToRange(pieces.Navigation, server.Follow(quota: 50, cooldown: 60f)), At(5.5f, 5.5f), Tuning, Target(8.5f, 5.5f), 0.5f, run: false, context);
        Arrives(server, walk);
        walk.Target = Target(9.75f, 5.5f);
        for (int tick = 0; tick < 100 && !walk.Mover.PlanningPending; tick++) Tick(server, walk);
        Assert.Null(walk.Mover.ActivePathForTests);

        server.Join(100 * Starts);
        walk.Body = At(5.5f, 9.5f);
        int waited = 0;
        for (int tick = 0; tick < 200 && (waited == 0 || walk.Mover.PlanningWait == PlanningWait.Turn); tick++)
        {
            Assert.Equal(RangeMoveStatus.WaitingForPath, Tick(server, walk).Status);
            if (walk.Mover.PlanningWait == PlanningWait.Turn) waited++;
        }

        Assert.InRange(waited, 50, 100);
        Arrives(server, walk);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AMoverThatLacksABlockSaysSoAndFollowsItsTargetToWhereNoneIsMissing(bool takesTurns)
    {
        using var pieces = new PathWorldLoader(Field, InOneSquare);
        pieces.Load(new NavBlockPlace(0, 0));
        using GroundMoveContext context = Ground();
        using var server = new TurnServer();
        PiecesWalk walk = takesTurns ? Walk(server, pieces.Navigation, context)
            : new(new MoveToRange(pieces.Navigation), At(5.5f, 5.5f), Tuning, Target(40.5f, 5.5f), 0.5f, run: false, context);
        walk.Target = Target(90.5f, 5.5f);
        for (int tick = 0; tick < 5; tick++)
        {
            Assert.Equal(RangeMoveStatus.WaitingForPath, Tick(server, walk).Status);
            Assert.Equal(PlanningWait.Block, walk.Mover.PlanningWait);
        }

        server.Join(3 * Starts);
        walk.Target = Target(30.5f, 5.5f);
        int waited = 0;
        while (Tick(server, walk).Status == RangeMoveStatus.WaitingForPath)
        {
            Assert.Equal(PlanningWait.Turn, walk.Mover.PlanningWait);
            waited++;
        }

        Assert.Equal(takesTurns ? 3 : 0, waited);
        Arrives(server, walk);
    }

    // From the other place it asks anew. When its turn comes it is back, and lacks the same block.
    [Fact]
    public void AMoverPushedAsideAndBackWhileItLacksABlockWaitsForThatBlockAgain()
    {
        using var pieces = new PathWorldLoader(Field, InOneSquare);
        pieces.Load(new NavBlockPlace(0, 0));
        using GroundMoveContext context = Ground();
        using var server = new TurnServer();
        PiecesWalk walk = Walk(server, pieces.Navigation, context);
        walk.Target = Target(90.5f, 5.5f);
        MoveState place = walk.Body;
        for (int tick = 0; tick < 3; tick++) Tick(server, walk);
        server.Join(3 * Starts);
        walk.Body = At(5.5f, 9.5f);
        Tick(server, walk);
        Assert.Equal(PlanningWait.Turn, walk.Mover.PlanningWait);

        walk.Body = place;
        for (int tick = 0; tick < 3; tick++) Tick(server, walk);
        Assert.Equal((0, PlanningWait.Block), (server.Others, walk.Mover.PlanningWait));
        pieces.Load(new NavBlockPlace(1, 0));
        Arrives(server, walk);
    }

    [Fact]
    public void AMoverThatWaitsHearsOnItsNextTickThatThePoolIsGone()
    {
        using PathWorldLoader pieces = Load();
        using GroundMoveContext context = Ground();
        using var server = new TurnServer();
        PiecesWalk walk = Walk(server, pieces.Navigation, context);
        server.Join(2 * Starts);
        Assert.Equal(RangeMoveStatus.WaitingForPath, Tick(server, walk).Status);

        server.Pool.Dispose();
        Assert.Throws<ObjectDisposedException>(() => walk.Tick());
        Assert.False(walk.Mover.PlanningPending);
        walk.Mover.Reset();
    }
}
