using System;
using System.Collections.Generic;
using System.Threading;

namespace KhaozEngine.Navigation;

/// <summary>Who may plan in a tick. At most 16 searches start, each on one of 16 places. Every fourth start goes to the
/// far mover that waits longest, the others to the near one. An empty row leaves its start to the other row. The order
/// of the calls decides who waits longest, so they come in a fixed order. Calls that overlap are refused.</summary>
internal sealed class PlanningTurns
{
    /// <summary>The searches that start in one tick, and those that run at once.</summary>
    // One edit ends the routes of every mover beside it, and 200 searches over 30 m fill five ticks of a server.
    internal const int Places = 16;

    /// <summary>What all searches of a tick spend together.</summary>
    // Units of the search and never time, so every server ends its searches on the same ticks, a slow one just takes
    // longer. 30 m take 680,000 straight and 1,300,000 round a wall. The dearest unit measured took 2.4 ns, which makes
    // 5.8 ms of a tick of 33.
    internal const int WorkOfATick = 2_400_000;

    /// <summary>The searches of one number that a change of the map may break.</summary>
    // A mover beside somebody who edits now and then gets its route, and 16 beside one who never stops do not keep
    // every start.
    internal const int TriesOfANumber = 3;

    private const int SmallestShare = WorkOfATick / Places;
    private const int StartsForOneFar = 4;

    private static readonly Comparer<PlanningTurn> s_byNumber = Comparer<PlanningTurn>.Create((a, b) => a.Number.CompareTo(b.Number));

    private readonly PlanningTurn?[] _places = new PlanningTurn?[Places];
    private readonly SortedSet<PlanningTurn> _near = new(s_byNumber);
    private readonly SortedSet<PlanningTurn> _far = new(s_byNumber);
    private long? _hostTick;
    private long _tick, _lastNumber, _starts;
    private int _held, _startsLeft, _workLeft, _inCall;

    /// <summary>How often a tick was begun a second time, which changes nothing.</summary>
    internal long TicksBegunAgain { get; private set; }

    /// <summary>How often a waiting mover asked again in the same tick. It grows without end when no tick begins.</summary>
    internal long AskedAgain { get; private set; }

    /// <summary>Begins a tick of the host, before its movers. A mover that wants a route asks in every tick. One that did
    /// not ask in the last one loses its number, its turn or its search.</summary>
    internal void BeginTick(long hostTick)
    {
        using Call call = Enter();
        if (hostTick == _hostTick)
        {
            TicksBegunAgain++;
            return;
        }
        _hostTick = hostTick;
        _tick++;
        _startsLeft = Places;
        foreach (PlanningTurn? turn in _places)
            if (turn is not null && IsSilent(turn)) Drop(turn);
        while (CanStart && Next() is { } next)
        {
            RowOf(next).Remove(next);
            TakePlace(next, PlanningTurn.Step.Chosen);
        }

        // Who begins later in the tick only gets something when nobody has a share.
        _workLeft = _held == 0 ? WorkOfATick : 0;
        foreach (PlanningTurn? turn in _places)
            if (turn is not null) (turn.Work, turn.BeganLate) = (WorkOfATick / _held, false);
    }

    /// <summary>What the search of a mover may spend now. Zero means that it waits, or has spent its share.</summary>
    internal int Ask(PlanningTurn turn)
    {
        using Call call = Enter();
        if (IsSilent(turn)) Drop(turn);
        bool again = turn.AskedAt == _tick;
        turn.AskedAt = _tick;
        switch (turn.State)
        {
            case PlanningTurn.Step.Idle or PlanningTurn.Step.LacksBlock:
                DrawNumber(turn);
                if (CanStart && _workLeft >= SmallestShare && Next() is null)
                {
                    TakePlace(turn, PlanningTurn.Step.Searching);
                    turn.BeganLate = true;
                }
                else Queue(turn);
                break;
            case PlanningTurn.Step.Waiting:
                if (again) AskedAgain++;
                if (turn.Row == turn.Rank) break;
                RowOf(turn).Remove(turn);
                Queue(turn);
                break;
            case PlanningTurn.Step.Chosen:
                turn.State = PlanningTurn.Step.Searching;
                break;
        }
        if (!turn.Searches) return 0;
        int work = turn.BeganLate ? _workLeft : turn.Work;
        return work < PathPlanningConfig.MinimumQuotaUnits ? 0 : work;
    }

    /// <summary>Notes what a search spent.</summary>
    internal void Spend(PlanningTurn turn, int units)
    {
        using Call call = Enter();
        if (turn.BeganLate) _workLeft -= units;
        else turn.Work -= units;
    }

    /// <summary>Ends the search or the wait of a mover.</summary>
    internal void Leave(PlanningTurn turn)
    {
        using Call call = Enter();
        Drop(turn);
    }

    /// <summary>Ends a search on a map that changed. Its mover waits again, for some tries as long as it has waited.</summary>
    internal void StartOver(PlanningTurn turn)
    {
        using Call call = Enter();
        GiveBack(turn);
        if (++turn.BrokenTries == TriesOfANumber) DrawNumber(turn);
        Queue(turn);
    }

    /// <summary>Ends a search that needs a part of the map which is not loaded. Its mover asks again when that is there.</summary>
    internal void LackBlock(PlanningTurn turn)
    {
        using Call call = Enter();
        GiveBack(turn);
        turn.State = PlanningTurn.Step.LacksBlock;
    }

    /// <summary>Refuses a call that overlaps another one.</summary>
    internal Call Enter() => new(this);

    private bool CanStart => _startsLeft > 0 && _held < Places;

    private bool IsSilent(PlanningTurn turn) => turn.AskedAt < _tick - 1;

    private SortedSet<PlanningTurn> RowOf(PlanningTurn turn) => turn.Row == PlanningRank.Near ? _near : _far;

    private PlanningTurn? Next()
    {
        PlanningTurn? near = LongestWaiting(_near), far = LongestWaiting(_far);
        return _starts % StartsForOneFar == StartsForOneFar - 1 ? far ?? near : near ?? far;
    }

    private PlanningTurn? LongestWaiting(SortedSet<PlanningTurn> row)
    {
        while (row.Min is { } first)
        {
            if (!IsSilent(first)) return first;
            Drop(first);
        }
        return null;
    }

    private void Drop(PlanningTurn turn)
    {
        if (turn.State == PlanningTurn.Step.Waiting) RowOf(turn).Remove(turn);
        GiveBack(turn);
        turn.State = PlanningTurn.Step.Idle;
    }

    private void DrawNumber(PlanningTurn turn) => (turn.Number, turn.BrokenTries) = (++_lastNumber, 0);

    private void Queue(PlanningTurn turn)
    {
        turn.State = PlanningTurn.Step.Waiting;
        turn.Row = turn.Rank;
        RowOf(turn).Add(turn);
    }

    private void TakePlace(PlanningTurn turn, PlanningTurn.Step step)
    {
        turn.Place = Array.IndexOf(_places, null);
        _places[turn.Place] = turn;
        turn.State = step;
        _held++;
        _startsLeft--;
        _starts++;
    }

    private void GiveBack(PlanningTurn turn)
    {
        if (turn.Place < 0) return;
        _places[turn.Place] = null;
        turn.Place = -1;
        _held--;
    }

    internal readonly ref struct Call
    {
        private readonly PlanningTurns _turns;

        internal Call(PlanningTurns turns)
        {
            if (Interlocked.CompareExchange(ref turns._inCall, 1, 0) != 0)
                throw new InvalidOperationException("Calls into the planning turns must not overlap.");
            _turns = turns;
        }

        public void Dispose() => Volatile.Write(ref _turns._inCall, 0);
    }
}
