using System;
using System.Numerics;

namespace KhaozEngine.Navigation;

/// <summary>Answers the questions of <see cref="GridPathPlanner"/> with the native search, over a space alone or with
/// the decisions of a traversal graph.</summary>
internal sealed class NativeGridPlanner : IIncrementalRegionPathPlanner
{
    readonly NavSpace _space;
    readonly NavTraversalGraph? _traversal;
    readonly NavNativeHandle _view;
    readonly NavNativeSearchPool _searches = new();
    readonly bool _hasRegionSurfaces = true;

    internal NativeGridPlanner(NavSpace space, float hopCostCells = PlannerLinkPrices.DefaultHopCostCells)
        : this(space ?? throw new ArgumentNullException(nameof(space)), null, hopCostCells)
    {
    }

    internal NativeGridPlanner(NavTraversalGraph traversal, float hopCostCells = PlannerLinkPrices.DefaultHopCostCells)
        : this((traversal ?? throw new ArgumentNullException(nameof(traversal))).Space, traversal, hopCostCells)
    {
    }

    NativeGridPlanner(NavSpace space, NavTraversalGraph? traversal, float hopCostCells)
    {
        if (hopCostCells <= 0f)
            throw new ArgumentOutOfRangeException(nameof(hopCostCells), hopCostCells, "Hop cost cells must be positive.");
        _space = space;
        _traversal = traversal;
        foreach (NavGrid grid in space.Layers) _hasRegionSurfaces &= grid.HasSurfaceHeights;
        _view = NativeGridMap.Create(space, traversal, hopCostCells);
    }

    public NavPath FindPath(Vector3 start, Vector3 goal, float agentRadius, PathQueryBudget budget)
        => Ask(start, goal, agentRadius, budget).Path;

    public NavPath FindPath(Vector3 start, NavGoalRegion goal, float agentRadius, PathQueryBudget budget)
        => Ask(start, goal, agentRadius, budget).Path;

    /// <summary>The route to a point with the facts of its search.</summary>
    internal NavNativeRoute Ask(Vector3 start, Vector3 goal, float agentRadius, PathQueryBudget budget)
    {
        ValidateRadius(agentRadius);
        return _searches.Ask(_view, NavNativeQuery.ToPoint(start, goal, agentRadius, budget));
    }

    /// <summary>The route to a region with the facts of its search.</summary>
    internal NavNativeRoute Ask(Vector3 start, NavGoalRegion goal, float agentRadius, PathQueryBudget budget)
    {
        ValidateRegion(goal, agentRadius);
        return _searches.Ask(_view, ToRegion(start, goal, agentRadius, budget));
    }

    NavNativeQuery ToRegion(Vector3 start, NavGoalRegion goal, float agentRadius, PathQueryBudget budget)
        => NavNativeQuery.ToRegion(_view, start, goal, agentRadius, budget, measured: _traversal is null ? _space : null);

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

    NavSpace IIncrementalRegionPathPlanner.Space => _space;

    PathPlanWorkspaces IIncrementalRegionPathPlanner.CreateWorkspaces(int count, PathQueryBudget largestBudget)
    {
        RequireRequests();
        return new Workspaces(this, count, largestBudget);
    }

    void IIncrementalRegionPathPlanner.ValidateWorkspaces(PathPlanWorkspaces workspaces, PathQueryBudget budget)
    {
        if (!_hasRegionSurfaces)
            throw new ArgumentException("This planner does not support region requests.", nameof(workspaces));
        Require(workspaces).Validate(budget);
    }

    PathPlanRequest IIncrementalRegionPathPlanner.BeginPath(Vector3 start, NavGoalRegion goal, float agentRadius,
        PathQueryBudget budget, PathPlanWorkspaces workspaces)
    {
        RequireRequests();
        return Require(workspaces).Begin(start, goal, agentRadius, budget);
    }

    void RequireRequests()
    {
        if (!_hasRegionSurfaces)
            throw new NotSupportedException("Region requests require unconstrained traversal and surface heights on every grid layer.");
    }

    Workspaces Require(PathPlanWorkspaces workspaces)
    {
        ArgumentNullException.ThrowIfNull(workspaces);
        if (workspaces is not Workspaces pool || !ReferenceEquals(pool.Planner, this))
            throw new ArgumentException("The workspace pool belongs to another planner.", nameof(workspaces));
        return pool;
    }

    sealed class Workspaces(NativeGridPlanner planner, int count, PathQueryBudget largestBudget)
        : NavNativeWorkspaces(count, largestBudget)
    {
        internal NativeGridPlanner Planner => planner;

        internal void Validate(PathQueryBudget budget)
        {
            using var call = new PoolCall(this);
            ThrowIfDisposed();
            ValidateBudget(budget);
        }

        internal PathPlanRequest Begin(Vector3 start, NavGoalRegion goal, float radius, PathQueryBudget budget)
        {
            using var call = new PoolCall(this);
            ThrowIfDisposed();
            planner.ValidateRegion(goal, radius);
            ValidateBudget(budget);
            return Attach(new Request(this, start, goal, radius, budget));
        }
    }

    sealed class Request(Workspaces pool, Vector3 start, NavGoalRegion goal, float radius, PathQueryBudget budget)
        : NavNativePathRequest(pool, start)
    {
        private protected override bool SharesStart(Vector3 start, Vector3 feet)
            => pool.Planner._view.SharesStart(start, feet, radius, budget.SnapRadius);

        private protected override (NavNativeHandle View, NavNativeQuery Query) Freeze(Vector3 start)
            => (pool.Planner._view, pool.Planner.ToRegion(start, goal, radius, budget));
    }
}
