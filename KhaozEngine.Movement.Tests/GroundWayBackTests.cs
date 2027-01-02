using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Movement;
using KhaozEngine.Navigation;
using KhaozEngine.Tests.Movement.Fixtures;
using Xunit;

namespace KhaozEngine.Tests.Movement;

/// <summary>Bodies that the live controller holds near an edge, where no stand admits them.</summary>
public sealed class GroundWayBackTests
{
    private static readonly RouteApproachOptions Stalls = new() { Stall = new(8, 0.01f) };
    private static readonly RouteApproachOptions Creature = new()
    {
        CarryThroughStraightRuns = true,
        StraightenRoutes = true,
        Stall = new(8, 0.01f),
    };

    private static Vector3 OnTheLedge => new(-1.125f, EdgeScene.Top, -1.125f);

    private static Vector3 OnTheFloor => new(1.125f, 0f, -0.375f);

    [Theory]
    [InlineData(LedgeShape.Straight, false, false)]
    [InlineData(LedgeShape.Straight, false, true)]
    [InlineData(LedgeShape.Straight, true, false)]
    [InlineData(LedgeShape.OuterCorner, false, false)]
    [InlineData(LedgeShape.OuterCorner, true, false)]
    [InlineData(LedgeShape.InnerCorner, false, false)]
    [InlineData(LedgeShape.InnerCorner, true, false)]
    [InlineData(LedgeShape.BesideAWall, false, false)]
    [InlineData(LedgeShape.BesideAWall, false, true)]
    [InlineData(LedgeShape.BesideAWall, true, false)]
    public void FromEachMillimetreNearAnEdgeABodyComesBackAndGoesOn(LedgeShape shape, bool legacy, bool drops)
    {
        using var scene = new EdgeScene(shape, legacy, drops);
        int held = 0;
        for (int at = -200; at <= 200; at++)
        {
            (float x, float z) = Place(shape, at);
            if (scene.Settled(x, z) is not { } body) continue;
            Vector3 feet = scene.Feet(body);
            if (scene.Whole.AllowsSegment(feet, feet)) continue;
            held++;
            Vector3 goal = drops && at % 2 == 0 ? OnTheFloor : OnTheLedge;
            RouteApproachOptions options = at % 3 == 0 ? Creature : Stalls;
            // From the stand on the way is an ordinary one, so only some bodies go to its end.
            bool onlyBack = at % 5 != 0;
            List<WalkTick> whole = ComesBack(scene, scene.Whole, body, goal, options, onlyBack);
            if (at % 4 == 0)
                PiecesWalk.Same(whole, ComesBack(scene, scene.Pieces.Navigation, body, goal, options, onlyBack));
        }
        Assert.InRange(held, 150, 401);
    }

    [Theory]
    [InlineData(0.25f, false)]
    [InlineData(0.25f, true)]
    [InlineData(0.5f, false)]
    [InlineData(0.5f, true)]
    [InlineData(1f, false)]
    [InlineData(1f, true)]
    public void WhereverTheEdgeLiesWithinItsColumnEachBodyComesBack(float cell, bool legacy)
    {
        for (int eighths = 0; eighths < 8; eighths++)
        {
            using var scene = new EdgeScene(LedgeShape.Straight, legacy, cell: cell, within: eighths / 8f);
            float aside = cell * 0.3f;
            Vector3 goal = new(scene.Whole.Footprint.Options.MinX + 1.5f * cell, EdgeScene.Top, cell / 2f);
            int held = 0;
            for (int at = -60; at <= 100; at++)
            {
                if (scene.Settled(at / 500f, aside) is not { } body) continue;
                held++;
                if (scene.Whole.AllowsSegment(scene.Feet(body), scene.Feet(body))) continue;
                bool onlyBack = at % 20 != 0;
                List<WalkTick> whole = ComesBack(scene, scene.Whole, body, goal, Stalls, onlyBack);
                if (at % 10 == 0) PiecesWalk.Same(whole, ComesBack(scene, scene.Pieces.Navigation, body, goal, Stalls, onlyBack));
            }
            Assert.InRange(held, 100, 161);
        }
    }

    // From 0.2 m before the edge to 0.2 m beyond it, and beside that somewhere else on each millimetre.
    private static (float X, float Z) Place(LedgeShape shape, int at)
    {
        float beyond = at / 1000f, aside = (at + 200) * 37 % 250 / 1000f;
        return shape switch
        {
            LedgeShape.OuterCorner => (beyond, aside - 0.2f),
            LedgeShape.InnerCorner => (beyond, 0.05f - aside),
            LedgeShape.BesideAWall => (beyond, EdgeScene.Wall - 0.201f - aside / 4f),
            _ => (beyond, aside),
        };
    }

    private static List<WalkTick> ComesBack(EdgeScene scene, GroundNavigation map, in MoveState body, Vector3 goal,
        RouteApproachOptions options, bool onlyBack)
    {
        PiecesWalk walk = scene.Walk(map, body, goal, options);
        var ticks = new List<WalkTick>();
        Vector3? place = map.Map.WayBack(walk.Feet);
        Assert.True(place is not null, $"No way back from {walk.Feet}.");
        float away = Away(walk.Feet, place!.Value);
        while (ticks.Count < 240 && (ticks.Count == 0 || ticks[^1].Status != RangeMoveStatus.InRange))
        {
            ticks.Add(walk.Tick());
            if (onlyBack && map.AllowsSegment(walk.Feet, walk.Feet)) return ticks;
            if (place is not { } back) continue;
            float now = Away(walk.Feet, back);
            Assert.True(now <= away, $"From {scene.Feet(body)} the body went away from {back} at {walk.Feet}.");
            (away, place) = (now, map.Map.WayBack(walk.Feet));
            Assert.True(place is null || place == back, $"From {scene.Feet(body)} the place changed to {place} at {walk.Feet}.");
        }
        Assert.True(ticks[^1].Status == RangeMoveStatus.InRange,
            $"From {scene.Feet(body)} the body ended with {ticks[^1].Status} at {walk.Feet}.");
        Assert.Equal(goal.Y, walk.Feet.Y, 2);
        return ticks;
    }

    private static float Away(Vector3 feet, Vector3 place) => Vector2.Distance(new(feet.X, feet.Z), new(place.X, place.Z));

    [Theory]
    [InlineData(0.25f, false)]
    [InlineData(0.25f, true)]
    [InlineData(0.5f, false)]
    [InlineData(0.5f, true)]
    [InlineData(1f, false)]
    [InlineData(1f, true)]
    public void WhereverTheEdgesOfACornerLieWithinTheirColumnsEachBodyComesBack(float cell, bool legacy)
    {
        // Right before the middle of a column is the worst place, along one axis or both.
        foreach ((float within, float aside) in new[] { (0.46875f, 0.46875f), (0.46875f, 0.125f), (0.875f, 0.375f) })
        {
            using var scene = new EdgeScene(LedgeShape.OuterCorner, legacy, cell: cell, within: within, aside: aside);
            PhysicsNavBakeOptions options = scene.Whole.Footprint.Options;
            Vector3 goal = new(options.MinX + 1.5f * cell, EdgeScene.Top, options.MinZ + 1.5f * cell);
            int held = 0;
            for (int x = -2; x <= 9; x++)
                for (int z = -2; z <= 9; z++)
                {
                    if (scene.Settled(x / 50f, z / 50f) is not { } body) continue;
                    held++;
                    if (scene.Whole.AllowsSegment(scene.Feet(body), scene.Feet(body))) continue;
                    List<WalkTick> whole = ComesBack(scene, scene.Whole, body, goal, Stalls, onlyBack: true);
                    if (x == z) PiecesWalk.Same(whole, ComesBack(scene, scene.Pieces.Navigation, body, goal, Stalls, onlyBack: true));
                }
            Assert.InRange(held, 40, 144);
        }
    }

    [Fact]
    public void OnALedgeThatIsNarrowerThanTheBodyNoRouteBegins()
    {
        using var scene = new EdgeScene(LedgeShape.Narrow);
        foreach (float x in new[] { -0.3f, -0.15f, 0f, 0.05f })
        {
            MoveState body = Assert.NotNull(scene.Settled(x, 0.1f));
            foreach (GroundNavigation map in new[] { scene.Whole, scene.Pieces.Navigation })
            {
                PiecesWalk walk = scene.Walk(map, body, OnTheFloor);
                Assert.Equal(RangeMoveStatus.Unreachable, walk.Tick().Status);
                Assert.Equal(body.Position, walk.Body.Position);
            }
        }
    }

    [Fact]
    [Trait("Issue", "2595")]
    public void AWayBackToTheLedgeDoesNotStartAWalkToAnUnreachableFloor()
    {
        using var scene = new EdgeScene(LedgeShape.Straight);
        MoveState body = Assert.NotNull(scene.Settled(0.05f, 0.1f));
        foreach (GroundNavigation map in new[] { scene.Whole, scene.Pieces.Navigation })
        {
            Vector3 feet = scene.Feet(body);
            Assert.True(map.Map.AllowsStepBack(feet, Assert.NotNull(map.Map.WayBack(feet))));
            PiecesWalk below = scene.Walk(map, body, new(1.125f, 0f, 0.125f));
            Assert.Equal(RangeMoveStatus.Unreachable, below.Tick().Status);
            Assert.Equal(body.Position, below.Body.Position);
            Assert.Equal(RangeMoveStatus.InRange, scene.Walk(map, body, OnTheLedge).Go(240)[^1].Status);
        }
    }

    [Fact]
    public void TheBlockOfThePlaceIsWaitedForAndAClosedOneEndsTheWay()
    {
        using var scene = new EdgeScene(LedgeShape.Straight);
        MoveState body = Assert.NotNull(scene.Settled(0.05f, 0.1f));
        List<WalkTick> whole = scene.Walk(scene.Whole, body, OnTheLedge).Go(240);
        NavBlockPlace place = scene.Pieces.BlockAt(new(-0.375f, EdgeScene.Top, 0.125f));
        Assert.NotEqual(place, scene.Pieces.BlockAt(scene.Feet(body)));
        scene.Pieces.Unload(place);

        PiecesWalk closed = scene.Walk(scene.Pieces.Navigation, body, OnTheLedge, new() { GoesWithoutMissingBlocks = true });
        Assert.Equal(RangeMoveStatus.Unreachable, closed.Tick().Status);
        PiecesWalk walk = scene.Walk(scene.Pieces.Navigation, body, OnTheLedge);
        for (int tick = 0; tick < 5; tick++) Assert.Equal(RangeMoveStatus.WaitingForPath, walk.Tick().Status);
        Assert.Equal(body.Position, walk.Body.Position);
        while (scene.Pieces.LoadWanted() > 0) walk.Tick();
        List<WalkTick> after = walk.Go(240);
        Assert.Equal(RangeMoveStatus.InRange, after[^1].Status);
        Assert.InRange(after.Count, whole.Count - 1, whole.Count + 1);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void ABodyThatIsPushedToTheEdgeOnItsRouteGoesBackAndOn(bool pieces, bool drops)
    {
        using var scene = new EdgeScene(LedgeShape.Straight, drops: drops);
        GroundNavigation map = pieces ? scene.Pieces.Navigation : scene.Whole;
        Vector3 goal = drops ? OnTheFloor : new(-0.375f, EdgeScene.Top, -1.125f);
        MoveState body = Assert.NotNull(scene.Settled(drops ? -0.875f : -0.375f, drops ? 0.125f : 1.125f));
        int pushed = 1;
        for (; pushed < 60; pushed++)
        {
            PiecesWalk walk = scene.Walk(map, body, goal, Stalls);
            List<WalkTick> before = walk.Go(pushed);
            if (!walk.Body.Grounded || before[^1].Status == RangeMoveStatus.InRange) break;
            walk.Body = Assert.NotNull(scene.Settled(0.08f, walk.Feet.Z));
            Assert.NotNull(map.Map.WayBack(walk.Feet));
            Assert.Equal(RangeMoveStatus.InRange, walk.Go(240)[^1].Status);
        }
        Assert.InRange(pushed, 8, 59);
    }

    [Theory]
    [InlineData(-0.3f, false)]
    [InlineData(0.08f, false)]
    [InlineData(0.08f, true)]
    public void ABodyThatIsPushedWhileARootHoldsItBeforeItsRunStillComesDown(float to, bool pieces)
    {
        using var scene = new EdgeScene(LedgeShape.Straight, drops: true);
        MoveState body = Assert.NotNull(scene.Settled(-0.875f, 0.125f));
        for (int rooted = 1; rooted < 10; rooted++)
        {
            PiecesWalk walk = scene.Walk(pieces ? scene.Pieces.Navigation : scene.Whole, body, OnTheFloor, Stalls);
            walk.Go(rooted);
            walk.Body = walk.Body with { SpeedScale = 0f };
            walk.Go(3);
            walk.Body = Assert.NotNull(scene.Settled(to, walk.Feet.Z)) with { SpeedScale = 0f };
            walk.Go(3);
            walk.Body = walk.Body with { SpeedScale = 1f };
            Assert.Equal(RangeMoveStatus.InRange, walk.Go(240)[^1].Status);
            Assert.Equal(0f, walk.Feet.Y, 2);
        }
    }

    [Fact]
    public void ABodyThatIsPushedToAnEdgeWaitsForTheBlockOfItsStand()
    {
        using var scene = new EdgeScene(LedgeShape.Straight);
        NavBlockPlace other = scene.Pieces.BlockAt(new(-0.375f, EdgeScene.Top, -0.375f));
        scene.Pieces.Unload(other);
        MoveState body = Assert.NotNull(scene.Settled(-0.375f, 1.125f));
        PiecesWalk walk = scene.Walk(scene.Pieces.Navigation, body, new(-0.375f, EdgeScene.Top, 0.125f), Stalls);
        Assert.Equal(RangeMoveStatus.Following, walk.Tick().Status);
        walk.Body = body = Assert.NotNull(scene.Settled(0.05f, -0.3f));
        for (int tick = 0; tick < 20; tick++) Assert.Equal(RangeMoveStatus.WaitingForPath, walk.Tick().Status);
        Assert.Equal(body.Position, walk.Body.Position);
        while (scene.Pieces.LoadWanted() > 0) walk.Tick();
        Assert.Equal(RangeMoveStatus.InRange, walk.Go(240)[^1].Status);
    }

    [Fact]
    public void ARootedBodyKeepsItsPlaceAndGoesBackWhenTheRootEnds()
    {
        using var scene = new EdgeScene(LedgeShape.Straight);
        MoveState body = Assert.NotNull(scene.Settled(0.05f, 0.1f));
        PiecesWalk walk = scene.Walk(scene.Whole, body with { SpeedScale = 0f }, OnTheLedge, Stalls);
        for (int tick = 0; tick < 30; tick++) Assert.Equal(RangeMoveStatus.Following, walk.Tick().Status);
        Assert.Equal(body.Position, walk.Body.Position);
        walk.Body = walk.Body with { SpeedScale = 1f };
        Assert.Equal(RangeMoveStatus.InRange, walk.Go(240)[^1].Status);
    }

    [Fact]
    public void NobodyMayStandOrBeginAChargeWhereABodyOnlyGoesBack()
    {
        using var scene = new EdgeScene(LedgeShape.Straight);
        MoveState body = Assert.NotNull(scene.Settled(0.05f, 0.1f));
        Vector3 feet = scene.Feet(body), stand = Assert.NotNull(scene.Whole.Map.WayBack(feet));
        foreach (GroundNavigation map in new[] { scene.Whole, scene.Pieces.Navigation })
        {
            Assert.False(map.AllowsSegment(feet, feet));
            Assert.False(map.AllowsSegment(feet, stand));
            Assert.True(map.Map.AllowsStepBack(feet, stand));
            Assert.True(map.Map.SharesStart(feet, feet));
            Assert.False(map.Map.SharesStart(stand, feet));
            var stands = new List<Vector3>();
            map.Map.FindStands(feet, 0.3f, stands);
            Assert.DoesNotContain(stands, at => at.X > -0.2f && at.Y > 1f);
            GroundPursuitResult charge = new GroundPursuit(map).Admit(body, scene.Tuning,
                ReachTarget.Point(OnTheLedge + Vector3.UnitY * scene.Tuning.CapsuleHalfHeight), new(5f, 5f, 0.01f),
                scene.Context);
            Assert.Equal(GroundPursuitStatus.NoPath, charge.Status);
            Assert.Equal(GroundPursuitDetail.InvalidEntry, charge.Detail);
        }
    }
}
