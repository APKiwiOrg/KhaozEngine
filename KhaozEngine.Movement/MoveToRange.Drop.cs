using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Navigation;

namespace KhaozEngine.Movement;

public sealed partial class MoveToRange
{
    // The route can turn out to have no drop any more, and the question can throw after the follower gave its drop up.
    PathFollowOutput PrepareDrop<TPlanning>(in MoveState body, in MoveTuning tuning, bool run, float dt,
        GroundMoveContext context, PlayerPathInput? playerInput, Vector3 feet, NavGoalRegion goal) where TPlanning : struct
    {
        // A question in slices stops the body. On the ground each step of a run can still be taken back, so the question
        // about a goal that moved comes before the one that cannot.
        if (_follower.AsksInSlices && _drop!.Runs && !PlanningPending && !goal.Contains(feet) &&
            _follower.HasMoved(goal.Anchor) && !_drop.Leaves(body, tuning, run, dt, context, playerInput))
            return _follower.GoOnWithDrop();
        try
        {
            PathFollowOutput route = _follower.TickDropPreparation<TPlanning>(feet, goal, tuning.CapsuleRadius, _drop!.Runs);
            if (route.State == PathFollowState.WaitingForPath) _drop.Pause();
            return route;
        }
        finally
        {
            if (!_follower.HasDrop) _drop = null;
        }
    }

    bool TickDrop<TPlanning>(in MoveState body, in MoveTuning tuning, bool run, float dt,
        GroundMoveContext context, PlayerPathInput? playerInput, out RangeSteering steering) where TPlanning : struct
    {
        steering = _drop!.Tick(body, tuning, run, dt, context, playerInput, out bool complete, out bool replan);
        if (complete)
        {
            _follower.CompleteDrop();
            _drop = null;
            ClearStall();
            return false;
        }
        if (replan)
        {
            _drop = null;
            _follower.Reset<TPlanning>();
            ClearStall();
            return false;
        }
        if (steering.Status == RangeMoveStatus.Dropping && !body.Grounded) ClearStall();
        else if ((steering.Status is RangeMoveStatus.Following or RangeMoveStatus.Dropping) &&
            RangeApproachCore.TravelBound(body, tuning, run, dt, context) > 0)
            steering = Counted(body, steering);
        if (steering.Status == RangeMoveStatus.Blocked) _stalled = true;
        return true;
    }

    // A body that swims, or stays on the ground for whatever reason, may do so for ever, and the loader of a path world
    // would wait for the blocks that it holds. In the air it needs them for its landing.
    void EndHoldOffTheWay(in MoveState body)
    {
        if (body.Swimming || body.Grounded) _follower.WorldDrop?.LetGo();
    }
}
