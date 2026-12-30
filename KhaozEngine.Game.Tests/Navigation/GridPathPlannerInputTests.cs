using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Movement;
using KhaozEngine.Navigation;
using Xunit;
using static KhaozEngine.Tests.Navigation.DisconnectedPlannerFixture;
using static KhaozEngine.Tests.Navigation.GridPathRequestFixtures;

namespace KhaozEngine.Tests.Navigation;

/// <summary>What the planner makes of odd maps and questions, and what it asks for once.</summary>
[Collection("AllocSensitive")]
public class GridPathPlannerInputTests
{
    [Fact]
    public void AStartThatRoundsPastTheLastCellIsUnreachable()
    {
        // At 2^24 the float spacing is 2, so the centre of the last cell rounds onto the border behind it.
        const float origin = 16_777_216f;
        var planner = new GridPathPlanner(NavSpace.Single(Grid(2, 1, (x, _) => x == 1, originX: origin)));
        var start = new Vector3(origin + 2f, 0f, 0.5f);
        PathQueryBudget budget = Budget(8) with { SnapRadius = 3f };

        Assert.Equal(NavPathStatus.Unreachable, planner.FindPath(start, new NavGoalRegion(start, 0f, _ => true), 0f, budget).Status);
    }

    public static TheoryData<string, float> OddHeights
    {
        get
        {
            var rows = new TheoryData<string, float>();
            foreach (string shape in new[] { "capsule", "box", "point" })
                foreach (float height in new[] { float.NaN, float.PositiveInfinity }) rows.Add(shape, height);
            return rows;
        }
    }

    [Theory]
    [MemberData(nameof(OddHeights))]
    public void AGoalInReachSkipsACellWhoseHeightIsNotFinite(string shape, float height)
    {
        // The odd cell stands alone, because a step to it could close it.
        NavSpace space = NavSpace.Single(NavGrid.FromSurfaces(7, 1, 1f, 0f, 0f,
            (x, _) => new NavSurfaceSample(x != 5, x == 6 ? height : 0f, 2f), 0.4f, 1.8f));
        Assert.True(space.Layers[0].IsPassable(6, 0, 0f));
        var centre = new Vector3(5.5f, 0.9f, 0.5f);
        ReachTarget target = shape switch
        {
            "capsule" => ReachTarget.Capsule(new MovementBody(centre, 0.3f, 0.9f)),
            "box" => ReachTarget.Box(centre, new Vector3(0.3f, 0.5f, 0.3f), 0f),
            _ => ReachTarget.Point(centre),
        };
        NavGoalRegion goal = new ReachGoalSnapshot(target, 1f, 0.2f, 0.9f).CreateRegion(ReachGoalSnapshot.AnchorFor(target));

        NavPath path = new GridPathPlanner(space).FindPath(Start, goal, 0f, Budget(64));

        Assert.Equal(NavPathStatus.Complete, path.Status);
        Assert.Equal(new Vector2(4.5f, 0.5f), path.Waypoints[^1].Position);
    }

    [Theory]
    [InlineData(float.NaN, 0f, 0f)]
    [InlineData(float.PositiveInfinity, 0f, 0f)]
    [InlineData(1f, float.NaN, 0f)]
    [InlineData(1f, 0f, float.NegativeInfinity)]
    public void AGridWithoutAFiniteFrameIsRefusedByName(float cellSize, float originX, float originZ)
    {
        NavSpace space = NavSpace.Single(NavGrid.FromWalkable(2, 2, cellSize, originX, originZ, (_, _) => true));

        Assert.Equal("space", Assert.Throws<ArgumentException>(() => new GridPathPlanner(space)).ParamName);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ALinkOfAnUnknownKindIsRefusedByName(bool guarded)
    {
        var space = new NavSpace([Grid(3, 1, (_, _) => true)], [new NavLink(0, 0, 0, 0, 2, 0) { Kind = (NavLinkKind)7 }]);

        Assert.Equal("space", Assert.Throws<ArgumentException>(() => guarded
            ? new GridPathPlanner(space, Graph(space)) : new GridPathPlanner(space)).ParamName);
    }

    [Theory]
    [InlineData(NavLinkKind.Stair)]
    [InlineData(NavLinkKind.Drop)]
    public void AStairOrDropWithoutAPriceIsRefused(NavLinkKind kind)
    {
        // The centres lie further apart than a float can say, and neither grid has heights for a drop.
        NavGrid Far(float originX) => NavGrid.FromWalkable(1, 1, 1f, originX, 0f, (_, _) => true);
        var space = new NavSpace([Far(float.MaxValue), Far(-float.MaxValue)], [new NavLink(0, 0, 0, 1, 0, 0) { Kind = kind }]);

        Assert.Throws<ArgumentException>(() => new GridPathPlanner(space));
    }

    [Fact]
    public void AnEndlessSnapRadiusOnAClosedGridIsUnreachable()
    {
        var planner = new GridPathPlanner(NavSpace.Single(Grid(8, 8, (_, _) => false)));
        PathQueryBudget budget = Budget(8) with { SnapRadius = float.PositiveInfinity };

        Assert.Equal(NavPathStatus.Unreachable, planner.FindPath(Start, End(8).Anchor, 0f, budget).Status);
        Assert.Equal(NavPathStatus.Unreachable, planner.FindPath(Start, End(8), 0f, budget).Status);
    }

    [Fact]
    public void AGoalFunctionIsAskedOnceForEachCellThatTheBodyFits()
    {
        NavSpace space = NavSpace.Single(Grid(8, 8, (x, z) => (x, z) != (4, 4)));
        var asked = new List<Vector3>();
        var goal = new NavGoalRegion(new(4.5f, 0f, 4.5f), 3f, feet =>
        {
            asked.Add(feet);
            return false;
        });

        Assert.Equal(NavPathStatus.Unreachable, new GridPathPlanner(space).FindPath(new(1.5f, 0f, 1.5f), goal, 1.1f, Budget(64)).Status);

        NavGrid grid = space.Layers[0];
        var fitting = from z in Enumerable.Range(1, 7)
                      from x in Enumerable.Range(1, 7)
                      where grid.IsPassable(x, z, 1.1f)
                      select new Vector3(x + 0.5f, 0f, z + 0.5f);
        Assert.Equal(fitting, asked);
    }

    [Fact]
    public void PlannersOverOneSpaceKeepTheirOwnHopPrice()
    {
        var space = new NavSpace([Grid(9, 1, (_, _) => true)], [new NavLink(0, 0, 0, 0, 8, 0) { Kind = NavLinkKind.Hop }]);
        var cheap = new GridPathPlanner(space, hopCostCells: 2f);
        var dear = new GridPathPlanner(space, hopCostCells: 20f);

        Assert.Equal(NavWaypointKind.Hop, cheap.FindPath(Start, End(9), 0f, Budget(64)).Waypoints[^1].Kind);
        Assert.Equal(NavWaypointKind.Walk, dear.FindPath(Start, End(9), 0f, Budget(64)).Waypoints[^1].Kind);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OneMorePlannerOverTheSameMapCopiesNothingOfIt(bool guarded)
    {
        // The links are the part of the copy that the collector counts.
        const int links = 4096;
        var space = new NavSpace([Grid(64, 65, (_, _) => true)], Enumerable.Range(0, links)
            .Select(i => new NavLink(0, i % 64, i / 64, 0, i % 64, i / 64 + 1)).ToArray());
        NavTraversalGraph graph = Graph(space);
        GridPathPlanner Plan() => guarded ? new(space, graph) : new(space);
        _ = new GridPathPlanner(NavSpace.Single(Grid(2, 2, (_, _) => true)));

        long first = AllocationMeasurement.Measure("first planner over a map", () => GC.KeepAlive(Plan()));
        long second = AllocationMeasurement.Measure("second planner over a map", () => GC.KeepAlive(Plan()));

        Assert.True(first > 8 * links, $"The first planner allocated {first} bytes.");
        Assert.True(second < links, $"The second planner allocated {second} bytes.");
    }
}
