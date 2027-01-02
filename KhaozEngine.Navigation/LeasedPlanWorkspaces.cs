using System;
using System.Collections.Generic;
using System.Threading;

namespace KhaozEngine.Navigation;

/// <summary>The lease rules of every workspace pool: fixed slots, waiting in order, one call at a time and
/// disposal. A derived pool supplies what a slot holds.</summary>
internal abstract class LeasedPlanWorkspaces : PathPlanWorkspaces
{
    readonly int _count;
    readonly PathQueryBudget _largestBudget;
    readonly Stack<int> _free;
    LeasedPathRequest?[] _owners;
    LeasedPathRequest? _firstWaiter;
    LeasedPathRequest? _lastWaiter;
    LeasedPathRequest? _firstParked;
    int _inCall;
    long _waits;
    bool _disposed;

    private protected LeasedPlanWorkspaces(int count, PathQueryBudget largestBudget)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        if (float.IsNaN(largestBudget.SnapRadius))
            throw new ArgumentOutOfRangeException(nameof(largestBudget), "The snap radius limit must be ordered.");

        _count = count;
        _largestBudget = largestBudget;
        _free = new Stack<int>(count);
        _owners = new LeasedPathRequest?[count];
        for (int slot = 0; slot < count; slot++) _free.Push(slot);
    }

    public override int Count
    {
        get
        {
            using var call = new PoolCall(this);
            return _count;
        }
    }

    public override long Waits
    {
        get
        {
            using var call = new PoolCall(this);
            return _waits;
        }
    }

    /// <summary>Throws once the pool is disposed. Call inside a <see cref="PoolCall"/>.</summary>
    private protected void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    private protected void ValidateBudget(PathQueryBudget budget)
    {
        if (budget.MaxExpandedNodes > _largestBudget.MaxExpandedNodes || !(budget.SnapRadius <= _largestBudget.SnapRadius))
            throw new ArgumentException("The query budget exceeds the workspace pool's declared limits.", nameof(budget));
    }

    /// <summary>Who may search in a tick, in a pool whose movers take turns.</summary>
    internal virtual PlanningTurns? Turns => null;

    /// <summary>Whether a mover may begin its search now. One that may not waits in its row until then.</summary>
    internal bool HasTurn(PlanningTurn turn)
    {
        using var call = new PoolCall(this);
        if (_disposed) Turns!.Leave(turn);
        ThrowIfDisposed();
        AskFor(turn);
        return turn.Searches;
    }

    /// <summary>Ends the wait of a mover that has no request.</summary>
    internal void LeaveTurn(PlanningTurn turn)
    {
        using var call = new PoolCall(this);
        Turns!.Leave(turn);
    }

    /// <summary>What the search of a mover may spend now. Counts a mover that begins to wait.</summary>
    private protected int AskFor(PlanningTurn turn)
    {
        bool waited = turn.Waits == PlanningWait.Turn;
        int work = Turns!.Ask(turn);
        if (!waited && turn.Waits == PlanningWait.Turn) CountWait();
        return work;
    }

    /// <summary>The request that holds each slot.</summary>
    private protected LeasedPathRequest?[] Owners => _owners;

    /// <summary>What a request may spend now, up to its own limit. Zero while it waits for a slot.</summary>
    internal virtual int Admit(LeasedPathRequest request, int limit)
    {
        if (request.GaveSlotUp) JoinAgain(request);
        return request is { State: PathPlanState.Pending, Slot: >= 0 } ? limit : 0;
    }

    /// <summary>Notes what a request spent in its slot.</summary>
    internal virtual void Charge(LeasedPathRequest request, int spent)
    {
    }

    /// <summary>Gives a new request a free slot, or queues it behind the earlier waiters.</summary>
    private protected PathPlanRequest Attach(LeasedPathRequest request)
    {
        if (_firstWaiter is null && (_free.TryPop(out int slot) || TakeFromWaitingForMap(out slot)))
        {
            Grant(request, slot);
        }
        else
        {
            request.PreviousWaiter = _lastWaiter;
            if (_lastWaiter is { } tail) tail.NextWaiter = request;
            else _firstWaiter = request;
            _lastWaiter = request;
            _waits++;
        }
        return request;
    }

    private protected void CountWait() => _waits++;

    // Puts a request that gave its slot up behind the others again.
    void JoinAgain(LeasedPathRequest request)
    {
        Unpark(request);
        Attach(request);
    }

    // A request that waits for a part of the map keeps its slot only while nobody else needs one.
    bool TakeFromWaitingForMap(out int slot)
    {
        for (slot = 0; slot < _owners.Length; slot++)
            if (_owners[slot] is { WaitsForMap: true } owner)
            {
                Park(owner);
                _owners[slot] = null;
                return true;
            }
        return false;
    }

    /// <summary>Returns a lease only after the request has completed or been cancelled.</summary>
    internal virtual void Release(LeasedPathRequest request)
    {
        if (request.State == PathPlanState.Pending || !ReferenceEquals(request.Workspaces, this))
            throw new ArgumentException("Only a finished request from this pool can release a lease.", nameof(request));

        if (request.GaveSlotUp)
        {
            Unpark(request);
            return;
        }

        if (IsWaiting(request))
        {
            RemoveWaiter(request);
            return;
        }

        int slot = request.Slot;
        if (slot < 0) return;
        if (!ReferenceEquals(_owners[slot], request))
            throw new ArgumentException("This request does not hold the workspace lease.", nameof(request));

        _owners[slot] = null;
        if (_disposed) return;
        if (!GrantNext(slot)) _free.Push(slot);
    }

    void Park(LeasedPathRequest request)
    {
        request.GiveSlotUp();
        request.NextWaiter = _firstParked;
        if (_firstParked is { } first) first.PreviousWaiter = request;
        _firstParked = request;
    }

    void Unpark(LeasedPathRequest request)
    {
        LeasedPathRequest? previous = request.PreviousWaiter, next = request.NextWaiter;
        if (previous is not null) previous.NextWaiter = next;
        else _firstParked = next;
        if (next is not null) next.PreviousWaiter = previous;
        request.PreviousWaiter = null;
        request.NextWaiter = null;
        request.GaveSlotUp = false;
    }

    bool GrantNext(int slot)
    {
        if (_firstWaiter is not { } next) return false;
        RemoveWaiter(next);
        Grant(next, slot);
        return true;
    }

    internal virtual void RunCall(LeasedPathRequest request, PathWorkBudget? budget)
    {
        using var call = new PoolCall(this);
        request.RunOwnedCall(budget);
        if (_firstWaiter is null || request is not { WaitsForMap: true, Slot: >= 0 and var slot }) return;
        Park(request);
        _owners[slot] = null;
        GrantNext(slot);
    }

    public override void Dispose()
    {
        using var call = new PoolCall(this);
        if (_disposed) return;
        _disposed = true;
        while (_firstWaiter is { } next) next.CancelOwned();
        while (_firstParked is { } parked) parked.CancelOwned();
        foreach (LeasedPathRequest? owner in _owners) owner?.CancelOwned();
        _free.Clear();
        _owners = Array.Empty<LeasedPathRequest>();
        ClearWorkspaces();
    }

    /// <summary>Drops what the slots hold, after every request is cancelled.</summary>
    private protected abstract void ClearWorkspaces();

    // Keep both links on the request so a queued begin allocates the same as a leased begin.
    bool IsWaiting(LeasedPathRequest request) => request.PreviousWaiter is not null || ReferenceEquals(_firstWaiter, request);

    void RemoveWaiter(LeasedPathRequest request)
    {
        LeasedPathRequest? previous = request.PreviousWaiter, next = request.NextWaiter;
        if (previous is not null) previous.NextWaiter = next;
        else _firstWaiter = next;
        if (next is not null) next.PreviousWaiter = previous;
        else _lastWaiter = previous;
        request.PreviousWaiter = null;
        request.NextWaiter = null;
    }

    private protected void Grant(LeasedPathRequest request, int slot)
    {
        _owners[slot] = request;
        request.Slot = slot;
    }

    /// <summary>Refuses a call that overlaps another call into the pool.</summary>
    private protected readonly ref struct PoolCall
    {
        readonly LeasedPlanWorkspaces _pool;

        internal PoolCall(LeasedPlanWorkspaces pool)
        {
            if (Interlocked.CompareExchange(ref pool._inCall, 1, 0) != 0)
                throw new InvalidOperationException("Calls into a path workspace pool must not overlap.");
            _pool = pool;
        }

        public void Dispose() => Volatile.Write(ref _pool._inCall, 0);
    }
}
