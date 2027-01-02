using System;
using System.Numerics;
using KhaozEngine.Navigation;

namespace KhaozEngine.Tests.Movement.Fixtures;

/// <summary>The planner of a path world on which a change runs around every question for a drop.</summary>
internal sealed class UnsettledDrops(IRegionPathPlanner settled) : IIncrementalRegionPathPlanner
{
    private readonly IIncrementalRegionPathPlanner _settled = (IIncrementalRegionPathPlanner)settled;

    public bool SupportsRequests => _settled.SupportsRequests;

    public bool AlwaysRequests => _settled.AlwaysRequests;

    public NavRouteMap RouteMap => new Map(_settled.RouteMap);

    public NavPath FindPath(Vector3 start, Vector3 goal, float agentRadius, PathQueryBudget budget)
        => _settled.FindPath(start, goal, agentRadius, budget);

    public NavPath FindPath(Vector3 start, NavGoalRegion goal, float agentRadius, PathQueryBudget budget)
        => _settled.FindPath(start, goal, agentRadius, budget);

    public PathPlanWorkspaces CreateWorkspaces(int count, PathQueryBudget largestBudget)
        => _settled.CreateWorkspaces(count, largestBudget);

    public void ValidateWorkspaces(PathPlanWorkspaces workspaces, PathQueryBudget budget)
        => _settled.ValidateWorkspaces(workspaces, budget);

    public PathPlanRequest BeginPath(Vector3 start, NavGoalRegion goal, float agentRadius, PathQueryBudget budget,
        PathPlanWorkspaces? workspaces, PlanningTurn? turn) => _settled.BeginPath(start, goal, agentRadius, budget, workspaces, turn);

    private sealed class Map(NavRouteMap settled) : NavRouteMap
    {
        internal override bool IsSameAs(NavRouteMap other) => ReferenceEquals(this, other);

        internal override NavRouteAnswer OnLevel(NavPath path, int index, Vector2 begin, Vector3 feet)
            => settled.OnLevel(path, index, begin, feet);

        internal override NavRouteAnswer FindRest(NavPath path, Span<Vector3> feet, int first = 0)
            => settled.FindRest(path, feet, first);

        internal override NavRouteAnswer Drop(NavPath path, int index, out NavRouteDrop drop)
        {
            drop = default;
            return NavRouteAnswer.Unknown;
        }
    }
}
