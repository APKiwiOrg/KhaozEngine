using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using KhaozEngine.Locomotion;
using KhaozEngine.Movement;
using KhaozEngine.Native.Interop;
using KhaozEngine.Navigation;
using KhaozEngine.Tests.Movement.Fixtures;
using Xunit;
using static KhaozEngine.Tests.Movement.Fixtures.PiecesDrop;

namespace KhaozEngine.Tests.Movement;

/// <summary>Drops over an edge on a path world, whose blocks are changed on the way.</summary>
[Collection("AllocSensitive")]
public sealed class GroundPiecesDropTests
{
    private const uint Refused = (uint)khaoz_nav_piece_reason.KHAOZ_NAV_PIECE_REASON_OLD_BLOCKS;
    private static readonly RouteApproachOptions Stalls = new() { Stall = new(3, 0.01f) };

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(3, false)]
    [InlineData(4, false)]
    [InlineData(5, false)]
    [InlineData(2, true)]
    [InlineData(3, true)]
    [InlineData(4, true)]
    public void ADropOverPiecesIsThatOfTheWholeMapTickForTick(int cut, bool acrossSquares)
    {
        using var scene = new PiecesDrop(cut, acrossSquares);
        Assert.Equal(cut == 3, scene.Source != scene.Landing);

        List<WalkTick> whole = scene.Walk(scene.Whole).Go(240), pieces = scene.Walk(scene.Pieces.Navigation).Go(240);

        Assert.Contains(whole, tick => tick.Status == RangeMoveStatus.Dropping);
        Assert.Equal(RangeMoveStatus.InRange, whole[^1].Status);
        PiecesWalk.Same(whole, pieces);
    }

    [Fact]
    public void AChangeThatLastsIsNoObstacleAndHoldsNobodyWhoAlreadyRunsForTheEdge()
    {
        using var scene = new PiecesDrop(cut: 3);
        List<WalkTick> undisturbed = scene.Walk(scene.Whole).Go(240);
        int runs = undisturbed.FindIndex(tick => tick.Status == RangeMoveStatus.Dropping);
        int leaves = IntoTheAir(scene.Walk(scene.Whole));
        Assert.InRange(runs, 1, leaves - 2);
        for (int at = 0; at <= leaves; at++)
        {
            PiecesWalk walk = scene.Walk(scene.Pieces.Navigation, Stalls);
            var ticks = new List<WalkTick>();
            for (int tick = 0; tick < at; tick++) ticks.Add(walk.Tick());
            using (scene.Pieces.World.Revision.BeginChange())
                for (int tick = 0; tick < 12; tick++)
                {
                    ticks.Add(walk.Tick());
                    Assert.True(ticks[^1].Status is RangeMoveStatus.Following or RangeMoveStatus.WaitingForPath or
                        RangeMoveStatus.Dropping, $"{ticks[^1].Status} in a change before tick {at}");
                }

            if (at > runs) PiecesWalk.Same(undisturbed[..ticks.Count], ticks);
            else Assert.True(walk.Body.Grounded, $"Left without a hold in a change before tick {at}");
            Assert.Equal(RangeMoveStatus.InRange, walk.Go(240)[^1].Status);
            Assert.Equal(0f, walk.Feet.Y, 3);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ABlockThatIsReplacedMakesABodyPlanAgainUntilItRunsForTheEdge(bool underTheLanding)
    {
        using var scene = new PiecesDrop(cut: 3);
        List<WalkTick> undisturbed = scene.Walk(scene.Whole).Go(240);
        int runs = undisturbed.FindIndex(tick => tick.Status == RangeMoveStatus.Dropping);
        for (int at = 1; at <= IntoTheAir(scene.Walk(scene.Whole)); at++)
        {
            PiecesWalk walk = scene.Walk(scene.Pieces.Navigation, Stalls);
            for (int tick = 0; tick < at; tick++) walk.Tick();
            NavPath route = Assert.IsType<NavPath>(walk.Mover.ActivePathForTests);

            Assert.Equal(0u, scene.Pieces.Edit(underTheLanding ? scene.Landing : scene.Source).reason);
            WalkTick next = walk.Tick();

            if (at > runs) Assert.Equal(undisturbed[at], next);
            else Assert.NotSame(route, walk.Mover.ActivePathForTests);
            Assert.Equal(RangeMoveStatus.InRange, walk.Go(240)[^1].Status);
            Assert.Equal(0f, walk.Feet.Y, 3);
            Assert.Equal(0UL, scene.Pieces.OldBlocks.drops);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AGoalThatMovesOnTheWayIsAnsweredAsOnTheWholeMap(bool toTheLedge)
    {
        using var scene = new PiecesDrop(cut: 3);
        PiecesWalk undisturbed = scene.Walk(scene.Whole);
        int lands = IntoTheAir(undisturbed) + ToTheGround(undisturbed).Count;
        for (int at = 1; at <= lands + 1; at++)
        {
            PiecesWalk.Same(Moved(scene.Whole), Moved(scene.Pieces.Navigation));

            List<WalkTick> Moved(GroundNavigation map)
            {
                PiecesWalk walk = scene.Walk(map, Stalls, new PathFollowConfig { GoalRetargetTolerance = 0.1f });
                for (int tick = 0; tick < at; tick++) walk.Tick();
                walk.Target = toTheLedge ? Ledge : ReachTarget.Point(new(1.25f, Tuning.CapsuleHalfHeight, 0.5f));
                return walk.Go(120);
            }
        }
    }

    [Fact]
    public void ABodyWaitsOnTheLedgeForTheBlockOfItsLanding()
    {
        using var scene = new PiecesDrop(cut: 3);
        PiecesWalk walk = scene.From(Above, scene.Pieces.Navigation, Stalls);
        scene.Pieces.Unload(scene.Landing);

        Assert.All(walk.Go(30), tick => Assert.Equal(RangeMoveStatus.WaitingForPath, tick.Status));
        Assert.Equal(Above, walk.Feet);

        Assert.Equal(1, scene.Pieces.LoadWanted());
        Assert.Equal(RangeMoveStatus.InRange, walk.Go(240)[^1].Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AChangeUnderABodyInTheAirLeavesItsDropAlone(bool unloads)
    {
        using var scene = new PiecesDrop(cut: 3);
        PiecesWalk undisturbed = scene.Walk(scene.Whole);
        int leaves = IntoTheAir(undisturbed);
        List<WalkTick> fallen = ToTheGround(undisturbed);
        for (int at = 0; at < fallen.Count; at++)
        {
            PiecesWalk walk = scene.Walk(scene.Pieces.Navigation, Stalls);
            Assert.Equal(leaves, IntoTheAir(walk));
            List<WalkTick> before = [];
            for (int tick = 0; tick < at; tick++) before.Add(walk.Tick());

            if (unloads) scene.Pieces.Unload(scene.Source, scene.Landing);
            else Assert.Equal(0u, scene.Pieces.Edit(scene.Landing).reason);

            Assert.Equal(1UL, scene.Pieces.OldBlocks.drops);
            PiecesWalk.Same(fallen, [.. before, .. ToTheGround(walk)]);
            // The body ends its drop on the landing and plans from there, for which it needs the newest blocks.
            if (unloads)
            {
                Assert.Equal(RangeMoveStatus.WaitingForPath, walk.Go(20)[^1].Status);
                Assert.Equal(0UL, scene.Pieces.OldBlocks.drops);
                scene.Pieces.LoadAll();
            }
            Assert.Equal(RangeMoveStatus.InRange, walk.Go(240)[^1].Status);
            Assert.Equal(0UL, scene.Pieces.OldBlocks.drops);
        }
    }

    [Fact]
    public void ABodyThatStaysAtTheEdgeDoesNotHoldUpTheLoaderAndOneInTheAirDoes()
    {
        using var scene = new PiecesDrop(cut: 3, oldBlockBytes: 0);
        // It is rooted there and would drop as soon as it can move.
        PiecesWalk idle = scene.From(Above, scene.Pieces.Navigation);
        idle.Body = idle.Body with { SpeedScale = 0f };
        PiecesWalk walk = scene.Walk(scene.Pieces.Navigation);
        for (int tick = 0; tick < 5; tick++) Assert.Equal(RangeMoveStatus.Following, idle.Tick().Status);

        Assert.Equal(0u, scene.Pieces.Edit(scene.Landing).reason);
        Assert.Equal(RangeMoveStatus.Following, idle.Tick().Status);

        IntoTheAir(walk);
        khaoz_nav_piece_reason Edit() => (khaoz_nav_piece_reason)scene.Pieces.Edit(scene.Landing).reason;
        Assert.Equal(Refused, (uint)Edit());
        ToTheGround(walk);
        Assert.Equal(RangeMoveStatus.InRange, walk.Go(240)[^1].Status);
        Assert.Equal(0u, (uint)Edit());
    }

    [Theory]
    [InlineData("reset")]
    [InlineData("another range")]
    [InlineData("water")]
    public void WhatTakesTheLandingAwayEndsTheHoldInTheAir(string end)
    {
        using var scene = new PiecesDrop(cut: 3);
        PiecesWalk walk = scene.Walk(scene.Pieces.Navigation);
        IntoTheAir(walk);
        scene.Pieces.Unload(scene.Source, scene.Landing);
        Assert.Equal(1UL, scene.Pieces.OldBlocks.drops);

        switch (end)
        {
            case "reset":
                walk.Mover.Reset();
                break;
            case "another range":
                walk.Mover.Tick(walk.Body, Tuning, Floor, 0.5f, false, PiecesWalk.Dt, scene.Context);
                break;
            case "water":
                walk.Mover.Tick(walk.Body with { Swimming = true }, Tuning, Floor, 0.01f, false, PiecesWalk.Dt,
                    scene.Context);
                break;
        }

        Assert.Equal(0UL, scene.Pieces.OldBlocks.drops);
        // The body comes down all the same, and no direction on the way is anything but a number.
        Assert.All(ToTheGround(walk), tick => Assert.True(float.IsFinite(tick.Direction.X) && float.IsFinite(tick.Direction.Y)));
        Assert.Equal(0f, walk.Feet.Y, 3);
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(10, true)]
    public void ABodyWhoseWorldEndsOnItsDropComesDownAndIsToldSo(int ticks, bool falls)
    {
        using var scene = new PiecesDrop(cut: 3);
        PiecesWalk walk = scene.From(Above, scene.Pieces.Navigation);
        walk.Go(ticks);
        Assert.Equal(falls, !walk.Body.Grounded);
        scene.Pieces.Unload(scene.Source, scene.Landing);
        Assert.Equal(1UL, scene.Pieces.OldBlocks.drops);

        scene.Pieces.World.Dispose();

        Assert.Equal(0UL, scene.Pieces.OldBlocks.drops);
        Assert.Throws<InvalidOperationException>(() => walk.Go(60));
        Assert.True(walk.Body.Grounded);
        if (falls) Assert.Equal(0f, walk.Feet.Y, 3);
    }

    [Fact]
    public void AMoverThatIsThrownAwayInTheAirLeavesNoHold()
    {
        using var scene = new PiecesDrop(cut: 3);
        Forget(scene);
        scene.Pieces.Unload(scene.Source, scene.Landing);

        GC.Collect();
        GC.WaitForPendingFinalizers();

        Assert.Equal(0UL, scene.Pieces.OldBlocks.drops);

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void Forget(PiecesDrop scene) => IntoTheAir(scene.Walk(scene.Pieces.Navigation));
    }

    [Fact]
    public void ABodyThatGivesUpInItsRunEndsItsHold()
    {
        using var scene = new PiecesDrop(cut: 3);
        // It makes less way than its owner asks for, and its owner leaves it as it is.
        PiecesWalk walk = scene.From(Above, scene.Pieces.Navigation, new() { Stall = new(3, 1f) });
        Assert.Equal(RangeMoveStatus.Dropping, walk.Tick().Status);
        scene.Pieces.Unload(scene.Source, scene.Landing);
        Assert.Equal(1UL, scene.Pieces.OldBlocks.drops);

        Assert.Equal(RangeMoveStatus.Blocked, walk.Go(3)[^1].Status);

        Assert.True(walk.Body.Grounded);
        Assert.Equal(0UL, scene.Pieces.OldBlocks.drops);
    }

    [Fact]
    public void FallingBodiesAloneCanFillTheBudgetAndTheChangeGoesThroughOnceTheyHaveLanded()
    {
        using var scene = new PiecesDrop(cut: 3, oldBlockBytes: 60_000);
        var falling = new List<PiecesWalk>();
        uint reason = 0;
        // Each body falls with blocks of its own, because the loader replaces them between two bodies.
        while (reason == 0 && falling.Count < 20)
        {
            PiecesWalk walk = scene.From(Above, scene.Pieces.Navigation);
            IntoTheAir(walk);
            falling.Add(walk);
            reason = scene.Pieces.Edit(scene.Landing).reason;
        }
        Assert.Equal(Refused, reason);
        Assert.InRange(falling.Count, 2, 19);
        Assert.InRange(scene.Pieces.OldBlocks.bytes, 1UL, 60_000UL);

        foreach (PiecesWalk walk in falling) Assert.Equal(RangeMoveStatus.InRange, walk.Go(240)[^1].Status);

        Assert.Equal(0u, scene.Pieces.Edit(scene.Landing).reason);
        Assert.Equal(0UL, scene.Pieces.OldBlocks.drops);
    }

    [Fact]
    public void AHoldIsOnlyGivenOnACurrentRouteAndItsBlocksAloneTellTheLanding()
    {
        using var scene = new PiecesDrop(cut: 3, roofed: true);
        GroundNavigation map = scene.Pieces.Navigation;
        (NavPath path, _, NavWorldDrop drop) = Drop(map);
        Assert.False(drop.Lands(Below));

        Assert.Equal(0u, scene.Pieces.Edit(scene.Landing).reason);

        Assert.False(drop.TakeHold());
        Assert.Equal(0UL, scene.Pieces.OldBlocks.drops);
        Assert.Equal(NavRouteAnswer.Unknown, map.Map.Routes.Drop(path, path.Waypoints.Count - 1, out _));

        (path, _, drop) = Drop(map);
        Assert.True(drop.TakeHold());
        path.LetGo();
        scene.Pieces.Unload([.. scene.Pieces.Blocks]);

        Assert.True(drop.Lands(Below));
        Assert.False(drop.Lands(Above));
        // The floor goes on beside the landing, and there is a roof over it.
        Assert.False(drop.Lands(Below + 0.5f * Vector3.UnitX));
        Assert.False(drop.Lands(Below with { Y = PiecesDrop.Roof }));
        drop.LetGo();
        Assert.False(drop.Lands(Below));
        Assert.Equal(0UL, scene.Pieces.OldBlocks.drops);
    }

    [Fact]
    public void ARunThatCannotBeProvedHoldsNothing()
    {
        using var scene = new PiecesDrop(cut: 3);
        GroundNavigation map = scene.Pieces.Navigation;
        (_, NavDropTraversal traversal, NavWorldDrop pieces) = Drop(map);
        // A plate that the map does not know lies on the floor.
        using var covered = new ContactDropFixture(install: (world, builder) =>
            ContactNavigationFixture.Box(world, builder, "plate", new(0, 0, -8), new(8, 1, 8)));

        RangeMoveStatus Tick(GroundMoveContext context, float dt) => new ContactDropFollower(map, traversal, pieces)
            .Tick(Standing(Above), Tuning, false, dt, context, null, out _, out _).Status;

        Assert.Equal(RangeMoveStatus.Blocked, Tick(covered.Context, PiecesWalk.Dt));
        Assert.False(pieces.IsHeld);
        // The preview would have more ticks than it can count.
        Assert.Throws<ArgumentOutOfRangeException>(() => Tick(scene.Context, 1e-10f));
        Assert.False(pieces.IsHeld);
        Assert.Equal(RangeMoveStatus.Dropping, Tick(scene.Context, PiecesWalk.Dt));
        Assert.True(pieces.IsHeld);
    }

    [Fact]
    public void ABodyInTheAirKeepsItsHoldThroughAnException()
    {
        using var scene = new PiecesDrop(cut: 3);
        (_, NavDropTraversal traversal, NavWorldDrop pieces) = Drop(scene.Pieces.Navigation);
        var follower = new ContactDropFollower(scene.Pieces.Navigation, traversal, pieces);
        MoveState body = Standing(Above);
        for (int tick = 0; tick < 10 && body.Grounded; tick++)
            body = NpcGroundMovement.Step(body, Tick(Tuning), false, PiecesWalk.Dt, Tuning, scene.Context);
        Assert.False(body.Grounded);

        Assert.ThrowsAny<ArgumentException>(() => Tick(Tuning with { WalkSpeed = float.NaN }));

        Assert.True(pieces.IsHeld);
        Assert.Equal(RangeMoveStatus.Dropping, Tick(Tuning).Status);

        RangeSteering Tick(MoveTuning tuning)
            => follower.Tick(body, tuning, false, PiecesWalk.Dt, scene.Context, null, out _, out _);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void AJumpThatLeavesTheBodyAsItWasStopsItsRunForOneTickAsOnTheWholeMap(int ticks)
    {
        using var scene = new PiecesDrop(cut: 3);

        List<WalkTick> whole = Jumped(scene.Whole);

        Assert.Equal(RangeMoveStatus.InRange, whole[^1].Status);
        PiecesWalk.Same(whole, Jumped(scene.Pieces.Navigation));

        List<WalkTick> Jumped(GroundNavigation map)
        {
            PiecesWalk walk = scene.From(Above, map);
            for (int tick = 0; tick < ticks; tick++) Assert.Equal(RangeMoveStatus.Dropping, walk.Tick().Status);
            Assert.True(walk.Body.Grounded);
            Assert.Equal(RangeMoveStatus.Suspended, walk.Mover.Tick(walk.Body with { JumpBufferRemaining = 0.1f }, Tuning,
                Floor, 0.01f, false, PiecesWalk.Dt, scene.Context).Status);
            return walk.Go(240);
        }
    }

    [Fact]
    public void OnlyABodyOnTheGroundThatIsAsItWasTakesItsHoldAgain()
    {
        using var scene = new PiecesDrop(cut: 3);

        Assert.Equal((RangeMoveStatus.Dropping, true), WithoutItsHold(falls: false, speed: 1f));
        Assert.Equal((RangeMoveStatus.Following, false), WithoutItsHold(falls: false, speed: 0.5f));
        Assert.Equal((RangeMoveStatus.Suspended, false), WithoutItsHold(falls: true, speed: 1f));

        (RangeMoveStatus Status, bool IsHeld) WithoutItsHold(bool falls, float speed)
        {
            (_, NavDropTraversal traversal, NavWorldDrop pieces) = Drop(scene.Pieces.Navigation);
            var follower = new ContactDropFollower(scene.Pieces.Navigation, traversal, pieces);
            MoveState body = Standing(Above);
            for (int tick = 0; tick < (falls ? 10 : 1) && body.Grounded; tick++)
                body = NpcGroundMovement.Step(body, Tick(), false, PiecesWalk.Dt, Tuning, scene.Context);
            Assert.Equal(falls, !body.Grounded);
            pieces.LetGo();
            body = body with { SpeedScale = speed };
            RangeMoveStatus status = Tick().Status;
            bool held = pieces.IsHeld;
            pieces.LetGo();
            return (status, held);

            RangeSteering Tick() => follower.Tick(body, Tuning, false, PiecesWalk.Dt, scene.Context, null, out _, out _);
        }
    }

    [Theory]
    [InlineData("jump", true)]
    [InlineData("jump", false)]
    [InlineData("root", true)]
    [InlineData("root", false)]
    public void ABodyThatIsStoppedInItsRunEndsTheHoldAndNeverLeavesWithoutOne(string stop, bool changes)
    {
        using var scene = new PiecesDrop(cut: 3);
        PiecesWalk walk = scene.From(Above, scene.Pieces.Navigation);
        Assert.Equal(RangeMoveStatus.Dropping, walk.Tick().Status);
        Assert.True(walk.Body.Grounded);
        if (changes)
        {
            scene.Pieces.Unload(scene.Source, scene.Landing);
            Assert.Equal(1UL, scene.Pieces.OldBlocks.drops);
        }

        MoveState stopped = stop == "jump" ? walk.Body with { JumpBufferRemaining = 0.1f } : walk.Body with { SpeedScale = 0f };
        walk.Mover.Tick(stopped, Tuning, Floor, 0.01f, false, PiecesWalk.Dt, scene.Context);

        Assert.Equal(0UL, scene.Pieces.OldBlocks.drops);
        if (changes) scene.Pieces.LoadAll();
        // The mover gets the body back as it was before the stop.
        for (int tick = 0; tick < 30 && walk.Body.Grounded; tick++) walk.Tick();
        scene.Pieces.Unload(scene.Source, scene.Landing);
        Assert.Equal(walk.Body.Grounded ? 0UL : 1UL, scene.Pieces.OldBlocks.drops);
    }

    [Theory]
    [InlineData(SilentWater.Point, false)]
    [InlineData(SilentWater.Trace, false)]
    [InlineData(SilentWater.Trace, true)]
    public void ABodyOnTheGroundWhoseWaterGivesNoAnswerHoldsNothing(SilentWater silent, bool landed)
    {
        var water = new SilentWaterField();
        using var scene = new PiecesDrop(cut: 3, acrossSquares: true, oldBlockBytes: 0, water: water);

        PiecesWalk.Same(Silenced(scene.Whole), Silenced(scene.Pieces.Navigation));
        Silenced(scene.Pieces.Navigation, () => Assert.Equal(0u, scene.Pieces.Edit(scene.Landing).reason));

        List<WalkTick> Silenced(GroundNavigation map, Action? change = null)
        {
            water.Silent = SilentWater.None;
            PiecesWalk walk = scene.From(Above, map);
            Assert.Equal(RangeMoveStatus.Dropping, walk.Tick().Status);
            if (landed)
            {
                IntoTheAir(walk);
                for (int tick = 0; tick < 120 && !walk.Body.Grounded; tick++) walk.Tick();
            }
            Assert.True(walk.Body.Grounded);
            Assert.Equal(landed ? 0f : 4f, walk.Feet.Y, 3);

            water.Silent = silent;
            if (silent == SilentWater.Point) Assert.Throws<InvalidOperationException>(() => walk.Tick());
            else Assert.Equal(RangeMoveStatus.Suspended, walk.Mover.Tick(walk.Body, Tuning, Floor, 0.01f, false,
                PiecesWalk.Dt, scene.Context).Status);
            change?.Invoke();
            water.Silent = SilentWater.None;
            return walk.Go(240);
        }
    }

    [Fact]
    public void AnEdgeThatBecomesASlopeIsRefusedUntilItIsAnEdgeAgain()
    {
        using var scene = new PiecesDrop(cut: 3);
        PiecesWalk walk = scene.From(Above, scene.Pieces.Navigation);
        walk.Body = walk.Body with { SpeedScale = 0f };
        Assert.Equal(RangeMoveStatus.Following, walk.Tick().Status);

        scene.Pieces.Show(scene.WithSlopes(), scene.MadeUpSlopes());

        Assert.All(walk.Go(5), tick => Assert.Equal(RangeMoveStatus.UnsupportedTransition, tick.Status));

        scene.Pieces.Show(scene.Whole);
        walk.Body = walk.Body with { SpeedScale = 1f };
        Assert.Equal(RangeMoveStatus.InRange, walk.Go(240)[^1].Status);
        Assert.Equal(0f, walk.Feet.Y, 3);
    }

    [Fact]
    public void ADropThatTheMapCannotTellNowIsNoObstacle()
    {
        using var scene = new PiecesDrop(cut: 3);
        GroundNavigation map = scene.Pieces.Navigation;
        var mover = new MoveToRange(new UnsettledDrops(map.Planner), scene.Whole.Graph.Space, map.AllowsSegment, null, Stalls);
        var walk = new PiecesWalk(mover, Standing(Above), Tuning, Floor, 0.01f, run: false, scene.Context);

        Assert.All(walk.Go(12), tick => Assert.Equal(RangeMoveStatus.WaitingForPath, tick.Status));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ADropOverASlopeInPiecesIsRefusedAsATransition(bool goesWithoutMissingBlocks)
    {
        using var fixture = new ContactTerrainFixture(4, terrainEvidence: true);
        MoveTuning tuning = ContactTerrainFixture.Tuning;
        using var pieces = new PathWorldLoader(fixture.Capture.BuildProfile(tuning, default,
            new GroundProfileOptions { MaxDropMetres = 6, AllowTerrainDescents = true })).LoadAll();
        var mover = new MoveToRange(pieces.Navigation, null,
            new RouteApproachOptions { GoesWithoutMissingBlocks = goesWithoutMissingBlocks });
        var body = new MoveState
        {
            Position = fixture.From + Vector3.UnitY * tuning.CapsuleHalfHeight,
            Grounded = true,
            SpeedScale = 1f,
        };
        var walk = new PiecesWalk(mover, body, tuning, ReachTarget.Point(fixture.To + Vector3.UnitY * tuning.CapsuleHalfHeight),
            0.01f, run: false, fixture.Context);

        Assert.Equal(RangeMoveStatus.UnsupportedTransition, walk.Go(120)[^1].Status);
        Assert.Equal(fixture.From.Y, walk.Feet.Y, 1);
    }

    /// <summary>The drop from the ledge to the floor on a route that was just found.</summary>
    private static (NavPath Route, NavDropTraversal Traversal, NavWorldDrop Pieces) Drop(GroundNavigation map)
    {
        NavPath route = map.Planner.FindPath(Above, Below, map.AgentRadius, PathQueryBudget.Default);
        Assert.Equal(NavRouteAnswer.Yes, map.Map.Routes.Drop(route, route.Waypoints.Count - 1, out NavRouteDrop drop));
        Assert.Equal((Above, Below), (drop.Traversal.StartFeet, drop.Traversal.LandingFeet));
        return (route, drop.Traversal, Assert.IsType<NavWorldDrop>(drop.World));
    }
}
