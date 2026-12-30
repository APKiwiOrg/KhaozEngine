namespace KhaozEngine.Navigation;

/// <summary>A request that works only while it holds a slot of its pool.</summary>
internal abstract class LeasedPathRequest : PathPlanRequest
{
    private protected LeasedPathRequest(LeasedPlanWorkspaces workspaces) => Workspaces = workspaces;

    internal LeasedPlanWorkspaces Workspaces { get; }

    /// <summary>The granted slot, or -1. Only the pool assigns it.</summary>
    internal int Slot { get; set; } = -1;

    internal LeasedPathRequest? PreviousWaiter { get; set; }

    internal LeasedPathRequest? NextWaiter { get; set; }

    private protected bool HasLease => Slot >= 0;

    private protected sealed override void RunGuardedCall(PathWorkBudget? budget) => Workspaces.RunCall(this, budget);

    internal void RunOwnedCall(PathWorkBudget? budget) => base.RunGuardedCall(budget);

    internal void CancelOwned() => CancelPending();

    private protected sealed override void AdvanceCore(PathWorkBudget budget)
    {
        if (!HasLease) return;
        try
        {
            int spent = 0;
            NavPath? path;
            try
            {
                path = RunSlice(budget.Units, ref spent);
            }
            finally
            {
                if (spent > 0) Spend(spent);
            }

            if (path is not null) Complete(path);
        }
        catch
        {
            CancelPending();
            throw;
        }
    }

    /// <summary>Runs up to <paramref name="quota"/> units, adding them to <paramref name="spent"/>, and returns
    /// the route once it is whole.</summary>
    private protected abstract NavPath? RunSlice(int quota, ref int spent);

    private protected sealed override void Release()
    {
        // The slot still names the workspace while the request cleans it, before the pool passes it on.
        try
        {
            ClearLease();
        }
        finally
        {
            Workspaces.Release(this);
            Slot = -1;
        }
    }

    /// <summary>Drops every reference into the leased workspace and unpublished route.</summary>
    private protected abstract void ClearLease();
}
