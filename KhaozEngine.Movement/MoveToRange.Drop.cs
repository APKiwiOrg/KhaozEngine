using KhaozEngine.Locomotion;

namespace KhaozEngine.Movement;

public sealed partial class MoveToRange
{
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
        EndHoldOffTheWay(body);
        return true;
    }

    // A body that swims, gave up or does something else on the ground is not on its way down any more. It may stay so for
    // ever, and the loader of a path world would wait for the blocks that it holds.
    void EndHoldOffTheWay(in MoveState body)
    {
        if (body.Swimming || (body.Grounded && (_stalled || body.Commitment.IsActive || body.JumpBufferRemaining > 0)))
            _follower.WorldDrop?.LetGo();
    }
}
