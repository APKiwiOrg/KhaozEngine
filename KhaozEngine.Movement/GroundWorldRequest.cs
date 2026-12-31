using System;
using System.Numerics;
using KhaozEngine.Navigation;

namespace KhaozEngine.Movement;

/// <summary>A question to a path world on a leased search. While it waits for a block it gives the search to the next
/// request in the queue, and joins the queue again when the map has changed.</summary>
internal sealed class GroundWorldRequest(GroundPlanningWorkspaces pool, GroundPlanner planner, GroundPathRun run)
    : LeasedPathRequest(pool)
{
    internal override bool WaitsForMap => run.Waits;

    public override bool StartsFrom(Vector3 feet) => GroundOwnRequest.StartsFrom(run, feet);

    private protected override bool CanGoOn() => run.CanGoOn();

    private protected override NavPath? RunSlice(int quota, ref int spent)
    {
        // A limit of zero runs to the end, and an advance always has at least one unit.
        uint limit = (uint)Math.Max(quota - spent, 1);
        return GroundOwnRequest.Publish(planner, run.Advance(pool.SearchAt(Slot), limit, ref spent));
    }

    private protected override void ClearLease()
    {
        if (!run.Started) return;
        run.StartOver();
        pool.GiveUp(Slot);
    }
}

/// <summary>A question to a path world by a mover without a pool. It runs to its end at once, unless it waits for a
/// block. Then it keeps its search until it goes on.</summary>
internal sealed class GroundOwnRequest(GroundPlanner planner, GroundPathRun run) : PathPlanRequest
{
    private NavNativeSearch? _search;

    internal override bool WaitsForMap => run.Waits;

    public override bool StartsFrom(Vector3 feet) => StartsFrom(run, feet);

    internal static bool StartsFrom(GroundPathRun run, Vector3 feet)
        => NavNativePathRequest.SameBits(run.Question.Start, feet) || run.Map.SharesStart(run.Question.Start, feet);

    internal static NavPath? Publish(GroundPlanner planner, NavNativeRoute? found)
    {
        if (found is not { } route) return null;
        planner.Record(route.Straightened ? route.Path : null);
        return route.Path;
    }

    private protected override void AdvanceCore(PathWorkBudget budget)
    {
        if (!run.CanGoOn()) return;
        _search ??= run.Map.World.Searches.TryTake(out NavNativeSearch? free) ? free : new NavNativeSearch();
        int spent = 0;
        NavPath? path;
        try
        {
            path = Publish(planner, run.Advance(_search, 0, ref spent));
        }
        catch
        {
            CancelPending();
            throw;
        }
        if (spent > 0) Spend(spent);
        if (path is not null) Complete(path);
    }

    private protected override void Release()
    {
        if (_search is not { } search) return;
        _search = null;
        if (run.Started && !search.TrySettle())
        {
            search.Dispose();
            return;
        }
        run.Map.World.Searches.Add(search);
    }
}
