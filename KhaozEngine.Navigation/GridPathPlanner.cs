using System;
using System.Collections.Generic;
using System.Numerics;

namespace KhaozEngine.Navigation;

/// <summary>Finds routes over the grids and links of a <see cref="NavSpace"/>, alone or with the decisions of a
/// <see cref="NavTraversalGraph"/>, through the search of <c>KhaozEngine.Native</c>. Planners over one space or graph
/// with one hop price share its native map, and threads may ask one planner at the same time.</summary>
public sealed class GridPathPlanner : IIncrementalRegionPathPlanner
{
    readonly NavSpace _space;
    readonly NavTraversalGraph? _traversal;
    readonly NavNativeHandle _map;
    readonly NavNativeSearchPool _searches = new();
    readonly bool _hasRegionSurfaces = true;

    /// <summary>Searches <paramref name="space"/>. Crossing a <see cref="NavLinkKind.Hop"/> costs the positive number of
    /// source cells in <paramref name="hopCostCells"/>.</summary>
    public GridPathPlanner(NavSpace space, float hopCostCells = 4f)
        : this(space ?? throw new ArgumentNullException(nameof(space)), hopCostCells, null)
    {
    }

    /// <summary>Searches the accepted cells, exits and links of <paramref name="traversal"/>, whose source grids and
    /// links <paramref name="space"/> must hold in the same order. Queries use the graph's own radius, and routes stay
    /// on cell centres.</summary>
    public GridPathPlanner(NavSpace space, NavTraversalGraph traversal, float hopCostCells = 4f)
        : this(ValidateTraversalSpace(space, traversal), hopCostCells, traversal)
    {
    }

    GridPathPlanner(NavSpace space, float hopCostCells, NavTraversalGraph? traversal)
    {
        if (hopCostCells <= 0f)
            throw new ArgumentOutOfRangeException(nameof(hopCostCells), hopCostCells, "Hop cost cells must be positive.");
        _space = space;
        _traversal = traversal;
        foreach (NavGrid grid in space.Layers) _hasRegionSurfaces &= grid.HasSurfaceHeights;
        _map = NativeGridMap.For(space, traversal, hopCostCells);
    }

    /// <summary>Finds a route to a point. Without a graph both ends snap to the nearest open cell within the budget's
    /// radius, and the route is pulled straight between links.</summary>
    public NavPath FindPath(Vector3 start, Vector3 goal, float agentRadius, PathQueryBudget budget)
        => Ask(start, goal, agentRadius, budget).Path;

    /// <summary>Finds a route to any cell of a region over grids with surface heights. It keeps every cell.</summary>
    public NavPath FindPath(Vector3 start, NavGoalRegion goal, float agentRadius, PathQueryBudget budget)
        => Ask(start, goal, agentRadius, budget).Path;

    /// <summary>The route to a point with the facts of its search.</summary>
    internal NavNativeRoute Ask(Vector3 start, Vector3 goal, float agentRadius, PathQueryBudget budget)
    {
        ValidateRadius(agentRadius);
        return _searches.Ask(_map, NavNativeQuery.ToPoint(start, goal, agentRadius, budget));
    }

    /// <summary>The route to a region with the facts of its search.</summary>
    internal NavNativeRoute Ask(Vector3 start, NavGoalRegion goal, float agentRadius, PathQueryBudget budget)
    {
        ValidateRegion(goal, agentRadius);
        return _searches.Ask(_map, ToRegion(start, goal, agentRadius, budget));
    }

    NavNativeQuery ToRegion(Vector3 start, NavGoalRegion goal, float agentRadius, PathQueryBudget budget)
        => NavNativeQuery.ToRegion(_map, start, goal, agentRadius, budget, measured: _traversal is null ? _space : null);

    static NavSpace ValidateTraversalSpace(NavSpace space, NavTraversalGraph traversal)
    {
        ArgumentNullException.ThrowIfNull(space);
        ArgumentNullException.ThrowIfNull(traversal);
        NavSpace snapshot = traversal.Space;
        if (space.Layers.Count != snapshot.Layers.Count || space.Links.Count != snapshot.Links.Count)
            throw new ArgumentException("Space must match the traversal graph's source topology.", nameof(space));
        for (int i = 0; i < space.Layers.Count; i++)
            if (!ReferenceEquals(space.Layers[i], snapshot.Layers[i]))
                throw new ArgumentException("Space must use the traversal graph's source grids.", nameof(space));
        for (int i = 0; i < space.Links.Count; i++)
            if (space.Links[i] != snapshot.Links[i])
                throw new ArgumentException("Space must match the traversal graph's source links.", nameof(space));
        return snapshot;
    }

    void ValidateRadius(float agentRadius)
    {
        if (_traversal is not null && agentRadius != _traversal.AgentRadius)
            throw new ArgumentException("Query radius must equal the traversal profile radius.", nameof(agentRadius));
    }

    void ValidateRegion(NavGoalRegion goal, float agentRadius)
    {
        ArgumentNullException.ThrowIfNull(goal);
        ValidateRadius(agentRadius);
        if (!_hasRegionSurfaces)
            throw new ArgumentException("Region queries require surface heights on every grid.", nameof(goal));
    }

    bool IIncrementalRegionPathPlanner.SupportsRequests => _hasRegionSurfaces;

    bool IIncrementalRegionPathPlanner.AlwaysRequests => false;

    NavRouteMap IIncrementalRegionPathPlanner.RouteMap => new NavSpaceRouteMap(_space);

    PathPlanWorkspaces IIncrementalRegionPathPlanner.CreateWorkspaces(int count, PathQueryBudget largestBudget)
    {
        RequireRequests();
        return new Workspaces(this, count, largestBudget);
    }

    void IIncrementalRegionPathPlanner.ValidateWorkspaces(PathPlanWorkspaces workspaces, PathQueryBudget budget)
    {
        if (!_hasRegionSurfaces)
            throw new ArgumentException("This planner does not support region requests.", nameof(workspaces));
        Workspaces.Require(workspaces).Validate(this, budget);
    }

    PathPlanRequest IIncrementalRegionPathPlanner.BeginPath(Vector3 start, NavGoalRegion goal, float agentRadius,
        PathQueryBudget budget, PathPlanWorkspaces? workspaces, PlanningTurn? turn)
    {
        RequireRequests();
        return Workspaces.Require(workspaces).Begin(this, start, goal, agentRadius, budget);
    }

    void RequireRequests()
    {
        if (!_hasRegionSurfaces)
            throw new NotSupportedException("Region requests require surface heights on every grid layer.");
    }

    /// <summary>The native searches leased to the requests of one planner.</summary>
    sealed class Workspaces(GridPathPlanner planner, int count, PathQueryBudget largestBudget)
        : NavNativeWorkspaces(count, largestBudget)
    {
        const string Foreign = "The workspace pool belongs to another planner.";

        internal GridPathPlanner Planner => planner;

        internal static Workspaces Require(PathPlanWorkspaces? workspaces)
        {
            ArgumentNullException.ThrowIfNull(workspaces);
            return workspaces as Workspaces ?? throw new ArgumentException(Foreign, nameof(workspaces));
        }

        internal void Validate(GridPathPlanner asking, PathQueryBudget budget)
        {
            using var call = new PoolCall(this);
            ThrowIfDisposed();
            if (!ReferenceEquals(planner, asking)) throw new ArgumentException(Foreign, "workspaces");
            ValidateBudget(budget);
        }

        internal PathPlanRequest Begin(GridPathPlanner asking, Vector3 start, NavGoalRegion goal, float radius,
            PathQueryBudget budget)
        {
            if (!ReferenceEquals(planner, asking)) throw new ArgumentException(Foreign, "workspaces");
            using var call = new PoolCall(this);
            ThrowIfDisposed();
            planner.ValidateRegion(goal, radius);
            ValidateBudget(budget);
            return Attach(new Request(this, start, goal, radius, budget));
        }
    }

    /// <summary>A region query of one planner spread over several calls.</summary>
    sealed class Request(Workspaces pool, Vector3 start, NavGoalRegion goal, float radius, PathQueryBudget budget)
        : NavNativePathRequest(pool, start)
    {
        private protected override bool SharesStart(Vector3 start, Vector3 feet)
            => pool.Planner._map.SharesStart(start, feet, radius, budget.SnapRadius);

        private protected override (NavNativeHandle View, NavNativeQuery Query) Freeze(Vector3 start)
            => (pool.Planner._map, pool.Planner.ToRegion(start, goal, radius, budget));
    }
}
