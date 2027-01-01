using System.Runtime.CompilerServices;
using KhaozEngine.Locomotion;
using KhaozEngine.Navigation;

namespace KhaozEngine.Movement;

public sealed partial class MoveToRange
{
    /// <inheritdoc cref="PathFollower.PlanningPending"/>
    public bool PlanningPending => _follower.PlanningPending;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    RangeSteering TickCore(in MoveState body, in MoveTuning tuning, in ReachTarget target,
        float range, bool run, float dt, GroundMoveContext context, PlayerPathInput? playerInput)
    {
        bool drops = false;
        try
        {
            RangeSteering steering = _follower.UsesPlanning
                ? TickCore<PathFollower.IncrementalPlanning>(body, tuning, target, range, run, dt, context, playerInput)
                : TickCore<PathFollower.SynchronousPlanning>(body, tuning, target, range, run, dt, context, playerInput);
            drops = steering.Status == RangeMoveStatus.Dropping;
            if (steering.Status == RangeMoveStatus.Suspended) _progress?.Suspend();
            return steering;
        }
        finally
        {
            if (!drops) EndHoldOffTheWay(body);
        }
    }
}
