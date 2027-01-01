using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Movement;
using KhaozEngine.Navigation;
using KhaozEngine.Tests.Movement.Fixtures;
using KhaozEngine.Tests.Movement.GroundCorpus;
using Xunit;

namespace KhaozEngine.Tests.Movement;

/// <summary>Movers on a path world whose blocks are all loaded walk as on the whole map, bit for bit.</summary>
public sealed class GroundPiecesWalkTests(GroundPursuitFixture scenes) : IClassFixture<GroundPursuitFixture>
{
    private const float Dt = PiecesWalk.Dt;

    [Theory]
    [InlineData(0, false)]
    [InlineData(0, true)]
    [InlineData(20_000, true)]
    public void MoversWalkOverPiecesAsOverTheWholeMap(int quota, bool straighten)
    {
        using var pieces = new PathWorldLoader(PiecesField.Whole).LoadAll();
        List<WalkTick>[] whole = Walk(PiecesField.Whole, quota, straighten);
        List<WalkTick>[] cut = Walk(pieces.Navigation, quota, straighten);

        for (int mover = 0; mover < whole.Length; mover++) PiecesWalk.Same(whole[mover], cut[mover]);
        Assert.Contains(whole, walk => walk[^1].Status == RangeMoveStatus.InRange);
        Assert.Equal(quota > 0, whole.Any(walk => walk.Any(tick => tick.Status == RangeMoveStatus.WaitingForPath)));
    }

    // Three movers take turns with one search, and their targets move on while they walk.
    private static List<WalkTick>[] Walk(GroundNavigation map, int quota, bool straighten)
    {
        using PathPlanWorkspaces? pool = quota > 0 ? map.CreatePlanningWorkspaces(1) : null;
        using GroundMoveContext context = PiecesField.Ground();
        var follow = new PathFollowConfig { Planning = pool is null ? null : new(new(quota), pool) };
        var options = new RouteApproachOptions { StraightenRoutes = straighten, Stall = new(30, 0.05f) };
        (Vector2 From, Vector2 To)[] ways = [(new(62.5f, 20.5f), new(80.5f, 12.5f)), (new(130.3f, 70.1f), new(150.5f, 40.5f)),
            (new(10.5f, 100.5f), new(68.9f, 64.2f))];
        PiecesWalk[] walks = [.. ways.Select(way => new PiecesWalk(new MoveToRange(map, follow, options),
            PiecesField.At(way.From.X, way.From.Y), PiecesField.Tuning, PiecesField.Target(way.To.X, way.To.Y), 0.5f, run: true, context))];
        List<WalkTick>[] walked = [.. walks.Select(_ => new List<WalkTick>())];
        for (int tick = 0; tick < 450; tick++)
            for (int mover = 0; mover < walks.Length; mover++)
            {
                if (tick is 60 or 200) walks[mover].Target = PiecesField.Target(ways[mover].To.X + tick * 0.02f, ways[mover].To.Y - 3f);
                walked[mover].Add(walks[mover].Tick());
            }
        return walked;
    }

    [Theory]
    [InlineData("two-layers")]
    [InlineData("three-layers")]
    public void ABodyOnARouteOverPiecesIsOnTheLevelsOfTheWholeMap(string name)
    {
        GroundNavigation whole = CorpusFixtures.Create(name).Map;
        using var pieces = new PathWorldLoader(whole).LoadAll();
        Vector3[] stands = CorpusFixtures.AcceptedFeet(whole);
        int on = 0, off = 0;
        for (int from = 0; from < stands.Length; from += 5)
            for (int to = from % 7; to < stands.Length; to += 13)
            {
                NavPath expected = Route(whole, from, to), route = Route(pieces.Navigation, from, to);
                Assert.Equal(WaypointBits.Levels(WaypointBits.Copy(expected)), WaypointBits.Levels(WaypointBits.Copy(route)));
                var begin = new Vector2(stands[from].X, stands[from].Z);
                for (int leg = 0; leg < expected.Waypoints.Count; leg++)
                {
                    NavWaypoint end = expected.Waypoints[leg];
                    // A body beside a stair is judged by its place on it, which the layer of a waypoint does not know.
                    bool flat = leg > 0 && expected.Waypoints[leg - 1].Layer == end.Layer && end.Kind == NavWaypointKind.Walk;
                    Vector2 low = flat ? expected.Waypoints[leg - 1].Position : end.Position;
                    foreach (Vector3 feet in stands.Where(at => ToLeg(new(at.X, at.Z), low, end.Position) < 1.5f))
                    {
                        NavRouteAnswer answer = whole.Map.Routes.OnLevel(expected, leg, begin, feet);
                        Assert.Equal(answer, pieces.Navigation.Map.Routes.OnLevel(route, leg, begin, feet));
                        if (answer == NavRouteAnswer.Yes) on++;
                        else off++;
                    }
                }
            }
        Assert.True(on > 0 && off > 0);

        NavPath Route(GroundNavigation map, int from, int to) => new GroundPlanner(map, straighten: true).FindPath(
            stands[from], stands[to], map.AgentRadius, PathQueryBudget.Default);

        static float ToLeg(Vector2 at, Vector2 from, Vector2 to)
        {
            float squared = Vector2.DistanceSquared(from, to);
            float along = squared == 0f ? 0f : Math.Clamp(Vector2.Dot(at - from, to - from) / squared, 0f, 1f);
            return Vector2.Distance(at, from + along * (to - from));
        }
    }

    [Fact]
    public void AMoverClimbsStairsOverPiecesAsOverTheWholeMap()
    {
        GroundPursuitFixture.PursuitScene scene = scenes.Detour;
        using var pieces = new PathWorldLoader(scene.Navigation).LoadAll();
        MoveState body = scene.Body(1.75f);

        List<WalkTick> climbed = Climb(scene.Navigation);
        PiecesWalk.Same(climbed, Climb(pieces.Navigation));
        Assert.Equal(RangeMoveStatus.InRange, climbed[^1].Status);
        Assert.True(climbed[^1].Position.Y > body.Position.Y + 0.5f);

        // On every tick the body is on the level of the leg that it walks.
        List<WalkTick> Climb(GroundNavigation map)
        {
            var walk = new PiecesWalk(new MoveToRange(map, null, new RouteApproachOptions { StraightenRoutes = true }), body,
                GroundPursuitFixture.Tuning, scene.Target(-1.25f, 0.25f, 0.9f), 0.1f, run: false, scene.Context);
            return walk.Go(400, _ =>
            {
                if (walk.Mover.ActivePathForTests is not { } route) return;
                Assert.Equal(NavRouteAnswer.Yes, map.Map.Routes.OnLevel(route, walk.Mover.ActiveWaypointIndexForTests,
                    new(body.Position.X, body.Position.Z), walk.Feet));
            });
        }
    }

    [Fact]
    public void APursuitRunsOverPiecesAsOverTheWholeMap()
    {
        using var field = new PathWorldLoader(PiecesField.Whole).LoadAll();
        Same(Chase(PiecesField.Whole), Chase(field.Navigation), GroundPursuitStatus.Arrived);
        GroundPursuitFixture.PursuitScene scene = scenes.Detour;
        using var ledge = new PathWorldLoader(scene.Navigation).LoadAll();
        Same(Down(scene, scene.Navigation), Down(scene, ledge.Navigation), GroundPursuitStatus.Arrived);

        static void Same(List<(GroundPursuitResult, Vector3)> whole, List<(GroundPursuitResult Result, Vector3)> pieces,
            GroundPursuitStatus end)
        {
            Assert.Equal(whole, pieces);
            Assert.Equal(end, pieces[^1].Result.Status);
        }
    }

    private static List<(GroundPursuitResult, Vector3)> Chase(GroundNavigation map)
    {
        using GroundMoveContext context = PiecesField.Ground();
        return Pursue(map, PiecesField.At(60.5f, 20.5f), PiecesField.Tuning, context, new(200f, 400f, 0.5f),
            tick => PiecesField.Target(90.5f + 0.05f * tick, 30.5f));
    }

    private static List<(GroundPursuitResult, Vector3)> Down(GroundPursuitFixture.PursuitScene scene, GroundNavigation map)
        => Pursue(map, scene.Body(surface: 0.9f), GroundPursuitFixture.Tuning, scene.Context, new(5f, 20f, 0.1f),
            _ => scene.Target());

    private static List<(GroundPursuitResult, Vector3)> Pursue(GroundNavigation map, MoveState body, MoveTuning tuning,
        GroundMoveContext context, GroundPursuitSettings settings, Func<int, ReachTarget> target)
    {
        var pursuit = new GroundPursuit(map);
        var walked = new List<(GroundPursuitResult Result, Vector3)> { (pursuit.Admit(body, tuning, target(0), settings, context), body.Position) };
        for (int tick = 0; tick < 1500 && walked[^1].Result.Status is GroundPursuitStatus.Ready or GroundPursuitStatus.Travelling; tick++)
        {
            GroundPursuitResult result = pursuit.Tick(body, tuning, target(tick), Dt, context);
            body = context.Step(body, result.Direction, true, Dt, tuning);
            walked.Add((result, body.Position));
        }
        return walked;
    }

    [Fact]
    public void AViewWithoutAnAreaAsksTheSamePathWorld()
    {
        GroundNavigation whole = CorpusFixtures.Create("marked").Map;
        using var pieces = new PathWorldLoader(whole);
        GroundNavigation view = pieces.Navigation.ExcludingAreas(CorpusFixtures.Area);
        Assert.Null(view.WholeSpace);
        Vector3[] feet = CorpusFixtures.AcceptedFeet(whole);
        Assert.DoesNotContain(feet, at => view.AllowsSegment(at, at));

        pieces.LoadAll();

        GroundNavigation expected = whole.ExcludingAreas(CorpusFixtures.Area);
        Assert.Contains(feet, at => !view.AllowsSegment(at, at));
        foreach (Vector3 from in feet)
            foreach (Vector3 to in feet)
                Assert.Equal(expected.AllowsSegment(from, to), view.AllowsSegment(from, to));
        NavPath Route(GroundNavigation map) => map.Planner.FindPath(feet[0], feet[^1], map.AgentRadius, PathQueryBudget.Default);
        Assert.Equal(WaypointBits.Copy(Route(expected)), WaypointBits.Copy(Route(view)));
        Assert.NotEqual(WaypointBits.Copy(Route(pieces.Navigation)), WaypointBits.Copy(Route(view)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ADropOverPiecesIsRefusedAsATransition(bool goesWithoutMissingBlocks)
    {
        using var fixture = new ContactDropFixture();
        MoveTuning tuning = ContactDropFixture.Tuning;
        using var pieces = new PathWorldLoader(fixture.Capture.BuildProfile(tuning, default,
            new GroundProfileOptions { MaxDropMetres = 6 })).LoadAll();
        var mover = new MoveToRange(pieces.Navigation, null,
            new RouteApproachOptions { GoesWithoutMissingBlocks = goesWithoutMissingBlocks });
        var body = new MoveState { Position = new(-1.25f, 4f + tuning.CapsuleHalfHeight, 0f), Grounded = true, SpeedScale = 1f };
        var walk = new PiecesWalk(mover, body, tuning, ReachTarget.Point(new(1.25f, tuning.CapsuleHalfHeight, 0f)), 0.01f,
            run: false, fixture.Context);

        List<WalkTick> walked = walk.Go(120);

        Assert.Equal(RangeMoveStatus.UnsupportedTransition, walked[^1].Status);
        Assert.InRange(walk.Feet.Y, 3.9f, 4.1f);
    }

    [Theory]
    [InlineData(6f, false)]
    [InlineData(6f, true)]
    [InlineData(0f, false)]
    public void AProfileWithDropsNeedsAWholeMap(float maxDropMetres, bool allowsTerrainDescents)
    {
        using var fixture = new ContactDropFixture();
        MoveTuning tuning = ContactDropFixture.Tuning;
        GroundNavigation whole = fixture.Capture.BuildProfile(tuning, default, new GroundProfileOptions { MaxDropMetres = 6 });
        using var pieces = new PathWorldLoader(whole).LoadAll();
        var options = new GroundProfileOptions { MaxDropMetres = maxDropMetres, AllowTerrainDescents = allowsTerrainDescents };
        GroundNavigation Make() => new(pieces.World, 0, tuning, whole.Footprint.Areas, options);

        if (maxDropMetres > 0) Assert.Throws<NotSupportedException>(Make);
        else Assert.NotNull(Make());
    }
}
