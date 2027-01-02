using System;
using System.Numerics;
using KhaozEngine.Navigation;

namespace KhaozEngine.Movement;

/// <summary>The searches leased to one profile's requests.</summary>
internal class GroundPlanningWorkspaces : NavNativeWorkspaces
{
    private readonly GroundNavigation? _navigation;

    internal GroundPlanningWorkspaces(GroundNavigation? navigation, int count, PathQueryBudget largestBudget)
        : base(count, largestBudget)
        => _navigation = navigation;

    internal static GroundPlanningWorkspaces Require(PathPlanWorkspaces? workspaces)
    {
        ArgumentNullException.ThrowIfNull(workspaces);
        return workspaces as GroundPlanningWorkspaces
            ?? throw new ArgumentException("The workspace pool belongs to another planner.", nameof(workspaces));
    }

    internal void Validate(GroundNavigation navigation, PathQueryBudget budget)
    {
        using var call = new PoolCall(this);
        ThrowIfDisposed();
        RequireProfile(navigation);
        ValidateBudget(budget);
    }

    /// <summary>Freezes a request. The planner's fallback is consumed only once the pool accepts the query. A mover brings
    /// its turn where movers take turns, and only there.</summary>
    internal PathPlanRequest Begin(GroundPlanner planner, Vector3 start, NavGoalRegion goal, PathQueryBudget budget,
        Action validate, PlanningTurn? turn = null)
    {
        using var call = new PoolCall(this);
        ThrowIfDisposed();
        RequireProfile(planner.Navigation);
        if (turn is null != Turns is null)
            throw new ArgumentException("A mover brings its turn where movers take turns, and only there.", nameof(turn));
        validate();
        ValidateBudget(budget);
        LeasedPathRequest request = planner.Navigation.Map.Request(this, planner,
            new(start, goal.Anchor, goal, budget, planner.BeginRoute()));
        request.Turn = turn;
        return turn is null ? Attach(request) : request;
    }

    private protected virtual void RequireProfile(GroundNavigation navigation)
    {
        if (!ReferenceEquals(_navigation, navigation))
            throw new ArgumentException("The workspace pool belongs to another planner.", "workspaces");
    }
}
