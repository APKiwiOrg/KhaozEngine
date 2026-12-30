using System;
using System.Numerics;
using KhaozEngine.Native.Interop;
using KhaozEngine.Navigation;

namespace KhaozEngine.Movement;

/// <summary>A native question spread over several owner calls, on the search of its slot.</summary>
internal sealed class GroundPathRequest : LeasedPathRequest
{
    private readonly GroundPlanningWorkspaces _pool;
    private readonly GroundPlanner _planner;
    private readonly Vector3 _start;
    private readonly NavGoalRegion _goal;
    private readonly PathQueryBudget _budget;
    private readonly bool _straighten;
    private GroundNativeSearch? _stopped;

    internal GroundPathRequest(GroundPlanningWorkspaces pool, GroundPlanner planner, Vector3 start, NavGoalRegion goal,
        float radius, PathQueryBudget budget, bool straighten)
        : base(pool)
    {
        _pool = pool;
        _planner = planner;
        _start = start;
        _goal = goal;
        _budget = budget;
        _straighten = straighten;
    }

    public override bool StartsFrom(Vector3 feet)
    {
        if (SameBits(_start.X, feet.X) && SameBits(_start.Y, feet.Y) && SameBits(_start.Z, feet.Z)) return true;
        return _planner.Navigation.SharesStart(_start, feet);
    }

    private protected override NavPath? RunSlice(int quota, ref int spent)
    {
        GroundNavigation navigation = _planner.Navigation;
        khaoz_nav_answer answer;
        GroundNativeSearch search = _pool.SearchAt(Slot);
        // A limit of zero runs to the end, and an advance always has at least one unit.
        uint limit = (uint)Math.Max(quota - spent, 1);
        if (_stopped is null)
        {
            var query = GroundQuery.ToRegion(navigation, _start, _goal, _budget, _straighten);
            khaoz_nav_question question = query.Question;
            question.work_limit = limit;
            answer = search.Start(navigation.NativeView, question, query.Cells);
        }
        else
            answer = search.Resume(limit);

        // The first operation of a call always runs, so a call can spend more than its limit.
        spent = checked(spent + (int)answer.work_spent);
        if (answer.state == (byte)khaoz_nav_state.KHAOZ_NAV_STATE_WORK_LIMIT)
        {
            _stopped = search;
            return null;
        }

        _stopped = null;
        NavPath path = search.Path(answer);
        _planner.Record(answer.straightened != 0 ? path : null);
        return path;
    }

    private protected override void ClearLease()
    {
        _stopped?.Settle();
        _stopped = null;
    }

    private static bool SameBits(float first, float second)
        => BitConverter.SingleToInt32Bits(first) == BitConverter.SingleToInt32Bits(second);
}
