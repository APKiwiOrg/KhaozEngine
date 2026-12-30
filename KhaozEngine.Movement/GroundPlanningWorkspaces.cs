using System;
using System.Numerics;
using KhaozEngine.Navigation;

namespace KhaozEngine.Movement;

/// <summary>Native searches leased to one profile's requests. Nothing here has the size of the map.</summary>
internal sealed class GroundPlanningWorkspaces : LeasedPlanWorkspaces
{
    private readonly GroundNavigation _navigation;
    private GroundNativeSearch?[] _searches;

    internal GroundPlanningWorkspaces(GroundNavigation navigation, int count, PathQueryBudget largestBudget)
        : base(count, largestBudget)
    {
        _navigation = navigation;
        _searches = new GroundNativeSearch?[count];
        for (int slot = 0; slot < count; slot++) _searches[slot] = new GroundNativeSearch();
    }

    internal GroundNativeSearch SearchAt(int slot) => _searches[slot] ??= new GroundNativeSearch();

    /// <summary>Gives up the question that stopped in a slot, so the pool keeps no map alive through it.</summary>
    internal void GiveUp(int slot)
    {
        if (_searches[slot] is not { } search) return;
        try
        {
            search.Settle();
        }
        catch (Exception error) when (error is InvalidOperationException or OutOfMemoryException)
        {
            // The slot must still reach the next request, so a search that cannot let go is replaced.
            search.Dispose();
            _searches[slot] = null;
        }
    }

    internal static GroundPlanningWorkspaces Require(PathPlanWorkspaces workspaces)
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

    /// <summary>Freezes a request. The planner's fallback is consumed only once the pool accepts the query.</summary>
    internal PathPlanRequest Begin(GroundPlanner planner, Vector3 start, NavGoalRegion goal, float radius,
        PathQueryBudget budget, Action validate)
    {
        using var call = new PoolCall(this);
        ThrowIfDisposed();
        RequireProfile(planner.Navigation);
        validate();
        ValidateBudget(budget);
        return Attach(new GroundPathRequest(this, planner, start, goal, radius, budget, planner.BeginRoute()));
    }

    private protected override void ClearWorkspaces()
    {
        foreach (GroundNativeSearch? search in _searches) search?.Dispose();
        _searches = [];
    }

    private void RequireProfile(GroundNavigation navigation)
    {
        if (!ReferenceEquals(_navigation, navigation))
            throw new ArgumentException("The workspace pool belongs to another planner.", "workspaces");
    }
}
