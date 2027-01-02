using System;
using KhaozEngine.Navigation;

namespace KhaozEngine.Movement;

/// <summary>One pool for all movers of a server, over every profile of a path world. Its movers take turns, and a request
/// has the search of a slot only while its mover has that place.</summary>
internal sealed class GroundTurnWorkspaces(PathQueryBudget largestBudget)
    : GroundPlanningWorkspaces(null, PlanningTurns.Places, largestBudget)
{
    internal override PlanningTurns Turns { get; } = new();

    /// <summary>Begins a tick of the host, before its movers, as <see cref="PlanningTurns.BeginTick"/> does.</summary>
    internal void BeginTick(long hostTick)
    {
        using var call = new PoolCall(this);
        ThrowIfDisposed();
        Turns.BeginTick(hostTick);
        // A mover that was thrown away never ends its search, which would hold old blocks for ever.
        foreach (LeasedPathRequest? owner in Owners)
            if (owner is not null && owner.Turn!.Place != owner.Slot) TakeSlot(owner);
    }

    internal override int Admit(LeasedPathRequest request, int limit)
    {
        ThrowIfDisposed();
        PlanningTurn turn = request.Turn!;
        bool waited = turn.Waits == PlanningWait.Turn;
        int work = Turns.Ask(turn);
        if (!waited && turn.Waits == PlanningWait.Turn) CountWait();
        if (work == 0) return 0;
        if (request.Slot < 0) Grant(request, turn.Place);
        return Math.Min(work, limit);
    }

    internal override void Charge(LeasedPathRequest request, int spent) => Turns.Spend(request.Turn!, spent);

    internal override void RunCall(LeasedPathRequest request, PathWorkBudget? budget)
    {
        using var call = new PoolCall(this);
        request.RunOwnedCall(budget);
        if (request.Slot < 0 || ((GroundWorldRequest)request).GoesOn) return;
        TakeSlot(request);
        if (request.WaitsForMap)
        {
            Turns.LackBlock(request.Turn!);
            return;
        }
        Turns.StartOver(request.Turn!);
        CountWait();
    }

    internal override void Release(LeasedPathRequest request)
    {
        if (request.Slot >= 0) Owners[request.Slot] = null;
        Turns.Leave(request.Turn!);
    }

    private protected override void RequireProfile(GroundNavigation navigation)
    {
        if (!navigation.Map.CanWait)
            throw new ArgumentException("Movers take turns only over a path world.", "workspaces");
    }

    private void TakeSlot(LeasedPathRequest request)
    {
        Owners[request.Slot] = null;
        request.GiveSlotUp();
    }
}
