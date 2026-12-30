using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Navigation;
using Xunit;

namespace KhaozEngine.Tests.Navigation.NativeJudge;

/// <summary>The price of a managed route: its edges, added as the search adds them. A pulled route has lost its cells, so
/// the same search is asked again for a region of the goal's one cell, which keeps them.</summary>
internal sealed class JudgePrices
{
    static readonly PathQueryBudget Resolve = new() { MaxExpandedNodes = 1 };

    readonly NavSpace _space;
    readonly NavTraversalGraph? _graph;
    readonly GridPathPlanner _planner;
    readonly Dictionary<(int Layer, Vector2 Centre), (int X, int Z)> _cells = [];
    readonly ILookup<(int Layer, int X, int Z), NavLink> _links;

    internal JudgePrices(JudgeMap map)
    {
        _space = map.WithFloors();
        _graph = map.Graph;
        _planner = _graph is null ? new(_space) : new(_space, _graph);
        for (int layer = 0; layer < _space.Layers.Count; layer++)
            for (int z = 0; z < _space.Layers[layer].Height; z++)
                for (int x = 0; x < _space.Layers[layer].Width; x++)
                    _cells.Add((layer, _space.Layers[layer].CellCenter(x, z)), (x, z));
        _links = (_graph?.Links ?? _space.Links).ToLookup(link => (link.FromLayer, link.FromX, link.FromZ));
    }

    /// <summary>The managed price of a route whose search opened that many cells.</summary>
    internal double Of(JudgeQuestion question, NavPath route, long expanded)
    {
        if (question.Region is null && _graph is null)
        {
            NavWaypoint goal = Cell(question.Goal, question);
            var (x, z) = _cells[(goal.Layer, goal.Position)];
            float height = _space.Layers[goal.Layer].RestingHeightAt(x, z)!.Value;
            var anchor = new Vector3(goal.Position.X, height, goal.Position.Y);
            long before = _planner.SynchronousWorkForTests.Expanded;
            route = _planner.FindPath(question.Start, new NavGoalRegion(anchor, 0f, feet => feet == anchor), question.Radius,
                question.Budget);
            Assert.Equal(expanded, _planner.SynchronousWorkForTests.Expanded - before);
        }
        return route.Status == NavPathStatus.Unreachable ? 0d : Sum(Cell(question.Start, question), route);
    }

    /// <summary>The cell where the managed search starts from a point: with every cell a goal it stops at once.</summary>
    internal NavWaypoint Cell(Vector3 point, JudgeQuestion question)
        => Assert.Single(_planner.FindPath(point, new NavGoalRegion(point with { Y = 0f }, 1e6f, _ => true), question.Radius,
            Resolve with { SnapRadius = question.Budget.SnapRadius }).Waypoints);

    double Sum(NavWaypoint start, NavPath route)
    {
        double price = 0d;
        NavWaypoint from = start;
        foreach (NavWaypoint to in route.Waypoints)
        {
            if (to != from) price += Edge(from, to);
            from = to;
        }
        return price;
    }

    float Edge(NavWaypoint from, NavWaypoint to)
    {
        var (x, z) = _cells[(from.Layer, from.Position)];
        var (tx, tz) = _cells[(to.Layer, to.Position)];
        if (to.Kind == NavWaypointKind.Walk && from.Layer == to.Layer)
        {
            Assert.True(Math.Max(Math.Abs(x - tx), Math.Abs(z - tz)) == 1);
            return PlannerWalkingPrices.Cost(_space.Layers[from.Layer].CellSize, x != tx && z != tz);
        }
        return _links[(from.Layer, x, z)].Where(link => (link.ToLayer, link.ToX, link.ToZ) == (to.Layer, tx, tz) &&
            (link.Kind == NavLinkKind.Stair ? NavWaypointKind.Walk : link.Kind == NavLinkKind.Hop ? NavWaypointKind.Hop : NavWaypointKind.Drop) == to.Kind)
            .Min(_planner.LinkCostMetersForTests);
    }
}
