using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Navigation;

namespace KhaozEngine.Movement;

public sealed partial class MoveToRange
{
    // Null on a whole map, where only the stall window of the caller ends a walk.
    private readonly WaypointProgress? _progress;

    // Ends a tick in which the body could move. Over a path world nobody stands before a waypoint for ever.
    private RangeSteering Steered<TPlanning>(in MoveState body, float dt, float bound, RangeSteering steering)
        where TPlanning : struct
    {
        // A stricter window of the caller can end the walk on the tick that makes a waypoint worth a report.
        WaypointAdvice advice = Look(body, dt, bound * steering.WorldDirection);
        steering = Counted(body, steering);
        if (_stalled) return steering;
        switch (advice)
        {
            case WaypointAdvice.PlanAgain:
                _follower.PlanAnew<TPlanning>();
                return Hold(RangeMoveStatus.Following);
            case WaypointAdvice.GiveUp:
                _stalled = true;
                return Hold(RangeMoveStatus.Blocked);
            default:
                return steering;
        }
    }

    private WaypointAdvice Look(in MoveState body, float dt, Vector2 step)
    {
        // A change or a missing block keeps the answer back, and others can plan first. The body waits for all three.
        if (_progress is null || _follower.WaitsForItsTurn || _follower.HeldByAChange || _follower.Level == NavRouteAnswer.Unknown ||
            _follower.ActivePath is not { Stands: { } stands } path) return WaypointAdvice.GoOn;
        var at = new Vector2(body.Position.X, body.Position.Z);
        return _progress.Observe(path, stands, _follower.ActiveWaypointIndex, _follower.WaypointsPassed, at,
            _follower.Level, dt, step);
    }
}
