using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Movement;
using KhaozEngine.Navigation;
using KhaozEngine.Tests.Movement.Fixtures;
using Xunit;

namespace KhaozEngine.Tests.Movement;

/// <summary>Bodies at an edge whose movers wait for their turn to plan.</summary>
public sealed class MoverTurnEdgeTests
{
    private const int Starts = PlanningTurns.Places;

    // Longer than the two times of three seconds after which a mover that comes no nearer gives up.
    private const int LongWait = 200;

    private static readonly RouteApproachOptions Stalls = new() { Stall = new(8, 0.01f) };
    private static readonly Vector3 Near = new(-0.875f, EdgeScene.Top, -0.875f), Far = new(-0.875f, EdgeScene.Top, 0.875f);

    private static WalkTick Tick(TurnServer server, PiecesWalk walk)
    {
        server.BeginTick();
        return walk.Tick();
    }

    private static ReachTarget At(EdgeScene scene, Vector3 feet) => ReachTarget.Point(feet + Vector3.UnitY * scene.Tuning.CapsuleHalfHeight);

    // It is pushed along the edge as well, so its route leads past another stand than the nearest one.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ABodyPushedToAnEdgeWaitsForItsTurnAndThenComesBack(bool waitsBefore)
    {
        using var scene = new EdgeScene(LedgeShape.Straight);
        using var server = new TurnServer();
        PiecesWalk walk = scene.Walk(scene.Pieces.Navigation, Assert.NotNull(scene.Settled(Near.X, Near.Z)), Far, Stalls, server.Follow(cooldown: 0f));
        for (int tick = 0; tick < 16; tick++) Assert.Equal(RangeMoveStatus.Following, Tick(server, walk).Status);
        server.Join(LongWait * Starts);
        if (waitsBefore) walk.Target = At(scene, Near);
        Assert.Equal(RangeMoveStatus.Following, Tick(server, walk).Status);
        Assert.Equal(waitsBefore ? PlanningWait.Turn : PlanningWait.None, walk.Mover.PlanningWait);

        ExpectWayBackInItsTurn(scene, server, walk, pushedTo: -1.3f);
    }

    // It is slow, so it has not passed the first stand of its way back when it is pushed again.
    [Fact]
    public void ABodyPushedAgainOnItsWayBackWhileItWaitsIsNotStuck()
    {
        using var scene = new EdgeScene(LedgeShape.Straight);
        using var server = new TurnServer();
        PiecesWalk walk = scene.Walk(scene.Pieces.Navigation, AtTheEdge(scene, -0.9f) with { SpeedScale = 0.05f }, Near, Stalls, server.Follow(cooldown: 0f));
        Assert.Equal(RangeMoveStatus.Following, Tick(server, walk).Status);
        NavPath? first = walk.Mover.ActivePathForTests;
        walk.Body = AtTheEdge(scene, 0.3f) with { SpeedScale = 0.05f };
        for (int tick = 0; tick < 60 && ReferenceEquals(walk.Mover.ActivePathForTests ?? first, first); tick++) Tick(server, walk);
        Assert.NotSame(first, walk.Mover.ActivePathForTests);

        server.Join(LongWait * Starts);
        walk.Target = At(scene, Far);
        Tick(server, walk);
        Assert.Equal(PlanningWait.Turn, walk.Mover.PlanningWait);
        ExpectWayBackInItsTurn(scene, server, walk, pushedTo: -0.9f);
    }

    private static MoveState AtTheEdge(EdgeScene scene, float z)
    {
        MoveState body = Assert.NotNull(scene.Settled(0.1f, z));
        Assert.NotNull(scene.Whole.Map.WayBack(scene.Feet(body)));
        return body;
    }

    // As many others ask after it as before it.
    private static void ExpectWayBackInItsTurn(EdgeScene scene, TurnServer server, PiecesWalk walk, float pushedTo)
    {
        walk.Body = AtTheEdge(scene, pushedTo) with { SpeedScale = walk.Body.SpeedScale };
        var statuses = new List<RangeMoveStatus>();
        for (bool joined = false; !joined || walk.Mover.PlanningWait == PlanningWait.Turn;)
        {
            Assert.InRange(statuses.Count, 0, 2 * LongWait);
            statuses.Add(Tick(server, walk).Status);
            if (joined || walk.Mover.PlanningWait != PlanningWait.Turn) continue;
            server.Join(LongWait * Starts);
            joined = true;
        }

        int stands = statuses.IndexOf(RangeMoveStatus.WaitingForPath);
        Assert.InRange(stands, 1, 60);
        Assert.All(statuses[..stands], status => Assert.Equal(RangeMoveStatus.Following, status));
        Assert.All(statuses[stands..^1], status => Assert.Equal(RangeMoveStatus.WaitingForPath, status));
        Assert.InRange(server.Others, (LongWait - 1) * Starts, LongWait * Starts);
        walk.Body = walk.Body with { SpeedScale = 1f };
        ExpectArrival(server, walk);
    }

    private static void ExpectArrival(TurnServer server, PiecesWalk walk)
    {
        RangeMoveStatus last = default;
        for (int tick = 0; tick < 600 && last != RangeMoveStatus.InRange; tick++) last = Tick(server, walk).Status;
        Assert.Equal(RangeMoveStatus.InRange, last);
        Assert.Equal(0, server.AskedAgain);
    }

    // It asks again after each cooldown, and its last answer stands until the next one.
    [Fact]
    public void ABodyThatStandsNowhereOnTheMapSaysSoWhileItWaitsToAskAgain()
    {
        using var scene = new EdgeScene(LedgeShape.Narrow);
        using var server = new TurnServer();
        PiecesWalk walk = scene.Walk(scene.Pieces.Navigation, Assert.NotNull(scene.Settled(-0.15f, 0f)), Near, Stalls, server.Follow(cooldown: 0f));
        Assert.Equal(RangeMoveStatus.Unreachable, Tick(server, walk).Status);

        server.Join(LongWait * Starts);
        int waited = 0;
        for (int tick = 0; tick < LongWait + 10; tick++)
        {
            Assert.Equal(RangeMoveStatus.Unreachable, Tick(server, walk).Status);
            if (walk.Mover.PlanningWait == PlanningWait.Turn) waited++;
        }
        Assert.Equal(LongWait, waited);
        Assert.Equal(0, server.AskedAgain);
    }

    // The goal moves back up, or behind the fence on the floor, on each tick of the way to the edge in turn.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NobodyLeavesTheGroundForAnOldGoalWhileItWaits(bool backUp)
    {
        using var scene = new EdgeScene(LedgeShape.Straight, drops: true, fenced: true);
        GroundNavigation map = scene.Pieces.Navigation;
        MoveState body = Assert.NotNull(scene.Settled(-1.125f, -0.375f));
        Vector3 before = new(1.125f, 0f, -0.375f), after = backUp ? Near with { Z = -1.125f } : new(1.125f, 0f, 0.625f);
        int leaves = PiecesDrop.IntoTheAir(scene.Walk(map, body, before, Stalls));
        var seen = new HashSet<RangeMoveStatus>();
        for (int at = 1; at < leaves; at++)
        {
            using var server = new TurnServer();
            PiecesWalk walk = scene.Walk(map, body, before, Stalls, server.Follow(tolerance: 0.1f, cooldown: 0f));
            for (int tick = 0; tick < at; tick++) Tick(server, walk);
            server.Join(60 * Starts);
            walk.Target = At(scene, after);
            int waited = 0;
            for (; Tick(server, walk).Status is var status && walk.Mover.PlanningWait == PlanningWait.Turn; waited++)
            {
                seen.Add(status);
                Assert.True(walk.Body.Grounded && walk.Feet.Y > EdgeScene.Top - 0.1f, FormattableString.Invariant($"Left for {walk.Feet} after the goal moved on tick {at}."));
            }
            Assert.Equal(60, waited);
            ExpectArrival(server, walk);
        }

        // It walks on to the edge, and there it stands.
        Assert.Equal([RangeMoveStatus.Following, RangeMoveStatus.WaitingForPath], new SortedSet<RangeMoveStatus>(seen));
    }

    // The old route still leads there by one more straight walk.
    [Fact]
    public void ABodyAtItsEdgeGivesItsNumberUpForAGoalThatItsRouteLeadsToAsWell()
    {
        using var scene = new PiecesDrop(cut: 3);
        using var server = new TurnServer();
        PiecesWalk walk = scene.Walk(scene.Pieces.Navigation, Stalls, server.Follow(tolerance: 0.1f, cooldown: 0f));
        Tick(server, walk);
        server.Join(60 * Starts);
        walk.Target = ReachTarget.Point(new(1.25f, PiecesDrop.Tuning.CapsuleHalfHeight, 0.5f));
        int waited = 0;
        while (Tick(server, walk).Status == RangeMoveStatus.Following && walk.Mover.PlanningWait == PlanningWait.Turn) waited++;

        Assert.InRange(waited, 1, 59);
        Assert.Equal(PlanningWait.None, walk.Mover.PlanningWait);
        PiecesDrop.IntoTheAir(walk);
        Assert.InRange(server.Others, 1, 60 * Starts);
    }

    // Its searches take several ticks, so a route is there when its goal has moved on, and the mover asks again before it
    // leaves the ground.
    [Theory]
    [InlineData(20)]
    [InlineData(100)]
    [InlineData(int.MaxValue)]
    public void ARunWhoseGoalMovesAllTheTimeAsksOnceInATick(int quota)
    {
        using var scene = new PiecesDrop(cut: 3);
        using var server = new TurnServer();
        PiecesWalk walk = scene.Walk(scene.Pieces.Navigation, Stalls, server.Follow(quota, tolerance: 0.1f));
        RangeMoveStatus last = default;
        for (int tick = 0; tick < 2_000 && last != RangeMoveStatus.InRange; tick++)
        {
            if (tick % 8 == 0) server.Join(3 * Starts);
            bool below = walk.Body.Grounded && walk.Feet.Y < 1f;
            walk.Target = below || tick % 16 < 8 ? PiecesDrop.Floor : ReachTarget.Point(new(1.25f, PiecesDrop.Tuning.CapsuleHalfHeight, 0.5f));
            last = Tick(server, walk).Status;
        }

        Assert.Equal(RangeMoveStatus.InRange, last);
        Assert.Equal(0, server.AskedAgain);
    }
}
