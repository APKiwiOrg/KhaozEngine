using System.Numerics;
using KhaozEngine.Locomotion;

namespace KhaozEngine.Movement;

public sealed partial class MoveToRange
{
    // Feet samples of counted ticks under RouteApproachOptions.Stall. Only the stall half of the ring is read.
    private readonly RangeProgressRing? _stallRing;
    private bool _stalled;

    // Records a steering or exhausted-corridor cooldown tick and latches Blocked when the window shows no ground made.
    private RangeSteering Counted(in MoveState body, RangeSteering steering)
    {
        // The body stands or turns back at a waypoint until the change ends, which is no obstacle. Nor is the wait for a
        // turn, because a new route comes after it.
        if (_stallRing is null || _follower.HeldByAChange || _follower.WaitsForItsTurn) return steering;
        _stallRing.Record(new Vector2(body.Position.X, body.Position.Z), 0f);
        RouteStallOptions stall = _options.Stall!;
        if (!_stallRing.StallBreached(stall.TravelMetres)) return steering;
        _stalled = true;
        return Hold(RangeMoveStatus.Blocked);
    }

    private void ClearStall()
    {
        _stallRing?.ClearAll();
        _progress?.Clear();
        _stalled = false;
    }
}
