using System;
using System.Numerics;
using KhaozEngine.Navigation;

namespace KhaozEngine.Movement;

/// <summary>A profile's ground planner over the native search, with or without straightening. The last choice only
/// matters on a path world.</summary>
internal sealed class GroundPlanner(GroundNavigation navigation, bool straighten,
    MissingBlocks missing = MissingBlocks.Close)
    : IStraighteningPlanner, IIncrementalRegionPathPlanner
{
    private bool _fallBack;

    internal GroundNavigation Navigation => navigation;

    internal MissingBlocks Missing => missing;

    public NavPath? LastStraightened { get; private set; }

    public void FallBackOnce() => _fallBack = true;

    public NavPath FindPath(Vector3 start, Vector3 goal, float agentRadius, PathQueryBudget budget)
    {
        ValidateRadius(agentRadius);
        return Publish(navigation.Map.FindPath(new(start, goal, null, budget, Straightens), missing));
    }

    public NavPath FindPath(Vector3 start, NavGoalRegion goal, float agentRadius, PathQueryBudget budget)
    {
        ArgumentNullException.ThrowIfNull(goal);
        ValidateRadius(agentRadius);
        RequireSurfaces();
        return Publish(navigation.Map.FindPath(new(start, goal.Anchor, goal, budget, Straightens), missing));
    }

    /// <summary>Clears the visible straightened route and captures the one-shot fallback for this plan.</summary>
    internal bool BeginRoute()
    {
        bool straight = Straightens;
        LastStraightened = null;
        _fallBack = false;
        return straight;
    }

    /// <summary>Records the published route only if straightening removed a waypoint.</summary>
    internal void Record(NavPath? straightened) => LastStraightened = straightened;

    private bool Straightens => straighten && !_fallBack;

    private NavPath Publish(NavNativeRoute route)
    {
        // Only a finished plan uses the fallback up. One that throws leaves it for the next.
        BeginRoute();
        Record(route.Straightened ? route.Path : null);
        return route.Path;
    }

    private void ValidateRadius(float radius)
    {
        if (radius != navigation.AgentRadius)
            throw new ArgumentException("Query radius must equal the baked profile radius.", nameof(radius));
    }

    private void RequireSurfaces()
    {
        if (!navigation.SupportsPlanningRequests)
            throw new ArgumentException("Region queries require surface heights on every grid.", "goal");
    }

    bool IIncrementalRegionPathPlanner.SupportsRequests => navigation.SupportsPlanningRequests;

    bool IIncrementalRegionPathPlanner.AlwaysRequests => navigation.Map.CanWait;

    NavRouteMap IIncrementalRegionPathPlanner.RouteMap => navigation.Map.Routes;

    PathPlanWorkspaces IIncrementalRegionPathPlanner.CreateWorkspaces(int count, PathQueryBudget largestBudget)
        => navigation.CreatePlanningWorkspaces(count, largestBudget);

    void IIncrementalRegionPathPlanner.ValidateWorkspaces(PathPlanWorkspaces workspaces, PathQueryBudget budget)
    {
        if (!navigation.SupportsPlanningRequests)
            throw new ArgumentException("This profile requires synchronous queries.", nameof(workspaces));
        GroundPlanningWorkspaces.Require(workspaces).Validate(navigation, budget);
    }

    PathPlanRequest IIncrementalRegionPathPlanner.BeginPath(Vector3 start, NavGoalRegion goal, float agentRadius,
        PathQueryBudget budget, PathPlanWorkspaces? workspaces, PlanningTurn? turn)
    {
        if (!navigation.SupportsPlanningRequests)
            throw new NotSupportedException("This ground navigation profile requires synchronous planning.");
        if (workspaces is null && navigation.Map.CanWait)
        {
            ArgumentNullException.ThrowIfNull(goal);
            ValidateRadius(agentRadius);
            return navigation.Map.Request(this, new(start, goal.Anchor, goal, budget, BeginRoute()));
        }
        return GroundPlanningWorkspaces.Require(workspaces).Begin(this, start, goal, budget, () =>
        {
            ArgumentNullException.ThrowIfNull(goal);
            ValidateRadius(agentRadius);
        }, turn);
    }
}
