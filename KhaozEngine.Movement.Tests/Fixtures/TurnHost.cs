using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Movement;
using KhaozEngine.Navigation;

namespace KhaozEngine.Tests.Movement.Fixtures;

/// <summary>A mover with one question after the other.</summary>
internal sealed class TurnMover(GroundTurnWorkspaces pool, GroundPlanner planner)
{
    internal PlanningTurn Turn { get; } = new();

    internal LeasedPathRequest Request { get; private set; } = null!;

    /// <summary>Whether it asks in every tick. One that does not is asleep or thrown away.</summary>
    internal bool Asks { get; set; } = true;

    /// <summary>The most that it spends in a tick, so a small one keeps its search in the middle.</summary>
    internal int Limit { get; set; } = int.MaxValue;

    /// <summary>The tick in which its last question first worked.</summary>
    internal long? Started { get; set; }

    internal bool IsDone => Request.State != PathPlanState.Pending;

    internal void Want(Vector3 start, Vector3 goal)
    {
        Started = null;
        Request = (LeasedPathRequest)pool.Begin(planner, start, SegmentAdmissionFixture.Goal(goal), PathQueryBudget.Default,
            () => { }, Turn);
    }
}

/// <summary>A server that ticks its movers in a fixed order, and counts what their searches really did.</summary>
internal sealed class TurnHost : IDisposable
{
    private readonly List<TurnMover> _movers = [];

    internal GroundTurnWorkspaces Pool { get; } = new(PathQueryBudget.Default);

    internal long Now { get; private set; } = -1;

    internal TurnMover Add(GroundNavigation navigation, Vector3 start, Vector3 goal, int limit = int.MaxValue)
    {
        var mover = new TurnMover(Pool, PlannerOf(navigation)) { Limit = limit };
        mover.Want(start, goal);
        _movers.Add(mover);
        return mover;
    }

    /// <summary>Gives the searches that began in this tick, and the units of all searches.</summary>
    internal (int Starts, long Work) Tick()
    {
        Pool.BeginTick(++Now);
        int starts = 0;
        long work = 0;
        foreach (TurnMover mover in _movers)
        {
            if (!mover.Asks || mover.IsDone) continue;
            bool searched = mover.Request.Slot >= 0;
            long before = mover.Request.WorkSpent;
            mover.Request.Advance(new(mover.Limit));
            work += mover.Request.WorkSpent - before;
            if (searched || mover.Request.WorkSpent == before) continue;
            starts++;
            mover.Started = Now;
        }
        return (starts, work);
    }

    internal static GroundPlanner PlannerOf(GroundNavigation navigation) => new(navigation, straighten: true, MissingBlocks.Wait);

    /// <summary>The same question at once, in a pool that nobody else uses.</summary>
    internal static PathPlanRequest Alone(GroundNavigation navigation, Vector3 start, Vector3 goal)
    {
        using PathPlanWorkspaces own = navigation.CreatePlanningWorkspaces(1);
        PathPlanRequest request = ((IIncrementalRegionPathPlanner)PlannerOf(navigation)).BeginPath(start,
            SegmentAdmissionFixture.Goal(goal), navigation.AgentRadius, PathQueryBudget.Default, own);
        request.Advance(new(int.MaxValue));
        return request;
    }

    public void Dispose()
    {
        foreach (TurnMover mover in _movers) mover.Request.Result?.LetGo();
        Pool.Dispose();
    }
}
