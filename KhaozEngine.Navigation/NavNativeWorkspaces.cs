using System;

namespace KhaozEngine.Navigation;

/// <summary>Native searches leased to one planner's requests. Nothing here has the size of the map.</summary>
internal abstract class NavNativeWorkspaces : LeasedPlanWorkspaces
{
    private NavNativeSearch?[] _searches;

    private protected NavNativeWorkspaces(int count, PathQueryBudget largestBudget)
        : base(count, largestBudget)
    {
        _searches = new NavNativeSearch?[count];
        for (int slot = 0; slot < count; slot++) _searches[slot] = new NavNativeSearch();
    }

    internal NavNativeSearch SearchAt(int slot) => _searches[slot] ??= new NavNativeSearch();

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

    private protected sealed override void ClearWorkspaces()
    {
        foreach (NavNativeSearch? search in _searches) search?.Dispose();
        _searches = [];
    }
}
