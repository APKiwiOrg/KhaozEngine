using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Navigation;

namespace KhaozEngine.Tests.Navigation;

/// <summary>One mover that wants one route after the other, or only one.</summary>
internal sealed class Planner(PlanningRank rank, int work)
{
    internal PlanningTurn Turn { get; } = new() { Rank = rank };

    /// <summary>Whether it asks in every tick. One that does not is asleep or gone.</summary>
    internal bool Asks { get; set; } = true;

    internal bool WantsMore { get; init; }

    /// <summary>How many of its next searches an edit breaks one tick after they began.</summary>
    internal int Breaks { get; set; }

    /// <summary>Whether each of its searches ends at a block that is not there, and an edit wakes it on every tick.</summary>
    internal bool LacksBlock { get; init; }

    internal int Starts { get; private set; }

    internal int Left { get; private set; }

    internal long? FirstStart { get; private set; }

    internal long? Done { get; private set; }

    /// <summary>Asks once and searches with what it gets. Gives what it spent.</summary>
    internal int Tick(PlanningTurns turns, long tick)
    {
        if (!Asks || Done is not null) return 0;
        bool searched = Turn.Searches;
        int units = turns.Ask(Turn);
        if (!Turn.Searches) return 0;
        if (!searched)
        {
            Starts++;
            FirstStart ??= tick;
            Left = work;
        }
        else if (Breaks > 0)
        {
            Breaks--;
            turns.StartOver(Turn);
            return 0;
        }
        int spent = Math.Min(Left, units);
        turns.Spend(Turn, spent);
        Left -= spent;
        if (LacksBlock)
        {
            turns.LackBlock(Turn);
            return spent;
        }
        if (Left > 0) return spent;
        turns.Leave(Turn);
        if (!WantsMore) Done = tick;
        return spent;
    }
}

/// <summary>A host that ticks its movers in a fixed order.</summary>
internal sealed class PlanningCrowd
{
    /// <summary>Units of a straight way over flat cells of a quarter metre.</summary>
    internal const int FiveMetres = 25_808, ThirtyMetres = 653_308;

    private long _tick;

    internal PlanningTurns Turns { get; } = new();

    internal List<Planner> Movers { get; } = [];

    /// <summary>The searches that started in each tick, and what all searches spent in it.</summary>
    internal List<(int Starts, long Work)> Ticks { get; } = [];

    internal List<Planner> Add(int count, PlanningRank rank, int work = FiveMetres, int breaks = 0, bool wantsMore = false,
        bool lacksBlock = false)
    {
        List<Planner> added = [.. Enumerable.Range(0, count).Select(_ => new Planner(rank, work)
        {
            Breaks = breaks, WantsMore = wantsMore, LacksBlock = lacksBlock,
        })];
        Movers.AddRange(added);
        return added;
    }

    internal void Tick()
    {
        Turns.BeginTick(_tick);
        int before = Movers.Sum(mover => mover.Starts);
        long spent = 0;
        foreach (Planner mover in Movers) spent += mover.Tick(Turns, _tick);
        Ticks.Add((Movers.Sum(mover => mover.Starts) - before, spent));
        _tick++;
    }

    /// <summary>Ticks until each of these has begun, and gives the longest time that one waited for it.</summary>
    internal long LongestWait(List<Planner> movers, int within = 10_000)
    {
        while (movers.Exists(mover => mover.FirstStart is null) && Ticks.Count < within) Tick();
        return movers.Count == 0 ? 0 : movers.Max(mover => mover.FirstStart ?? within);
    }
}
