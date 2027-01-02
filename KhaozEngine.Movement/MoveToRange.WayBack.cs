using System.Numerics;
using KhaozEngine.Locomotion;

namespace KhaozEngine.Movement;

public sealed partial class MoveToRange
{
    private enum WayBackTry : byte
    {
        None,
        NewRoute,
        NewRouteLater,
        RawRoute,
        NothingLeft,
    }

    // The waypoint that the last plan for a way back gave up, and how many the body had passed by then.
    private (Vector2 Waypoint, int Passed)? _gaveUp;

    // Ends a tick without a step. The body stays where it is, so a way back with nothing left to try would be refused on
    // the next tick too, and is none.
    private RangeSteering StandsStill<TPlanning>(in MoveState body, Vector3 feet, Vector2 waypoint, float dt, float bound,
        bool refused) where TPlanning : struct
    {
        WayBackTry next = NextTry(feet, waypoint);
        if (next == WayBackTry.NothingLeft) return Hold(RangeMoveStatus.Unreachable);
        RangeSteering steering = Steered<TPlanning>(body, dt, bound, Hold(RangeMoveStatus.Following));
        if (next == WayBackTry.NewRoute)
        {
            _gaveUp = (waypoint, _follower.WaypointsPassed);
            _follower.PlanAnew<TPlanning>();
        }
        else if (refused && next != WayBackTry.NewRouteLater) FallBackToRawRoute<TPlanning>();
        return steering;
    }

    // A body that something pushed to an edge goes back by a route of its own, which begins at the stand that it goes to.
    // So does one that came to where it may stand on the way, and gets no nearer to its first stand from there.
    private WayBackTry NextTry(Vector3 feet, Vector2 waypoint)
    {
        if (!HasWayBack(feet, waypoint)) return WayBackTry.None;
        if (LeadsBack(feet, waypoint) || GaveUp(feet, waypoint)) return WayBackTry.NothingLeft;
        // From the place of the last plan it would be the same route again.
        if (!HasMoved(feet)) return IsStraightened ? WayBackTry.RawRoute : WayBackTry.NothingLeft;
        // Something can push a body on every tick.
        bool pushedAgain = _gaveUp?.Passed == _follower.WaypointsPassed;
        return pushedAgain && !_follower.MayPlan ? WayBackTry.NewRouteLater : WayBackTry.NewRoute;
    }

    private bool HasWayBack(Vector3 feet, Vector2 waypoint)
        => _navigation?.Map.WayBack(feet) is not null || GaveUp(feet, waypoint) ||
            (_follower.ActiveWaypointIndex == 0 && LeadsBack(_follower.PlannedFrom, waypoint));

    private bool LeadsBack(Vector3 feet, Vector2 waypoint)
        => _navigation?.Map.WayBack(feet) is { } stand && new Vector2(stand.X, stand.Z) == waypoint;

    private bool GaveUp(Vector3 feet, Vector2 waypoint)
        => _gaveUp is { } last && last.Waypoint == waypoint && last.Passed == _follower.WaypointsPassed && !HasMoved(feet);

    private bool HasMoved(Vector3 feet)
    {
        Vector3 moved = feet - _follower.PlannedFrom;
        return new Vector2(moved.X, moved.Z).Length() >= WaypointProgress.LeastGain;
    }

    // A live shape can stop a step back that the map allows.
    private bool IsStoppedOnItsWayBack(in MoveState body, in MoveState predicted, Vector3 feet, Vector2 waypoint)
    {
        var from = new Vector2(body.Position.X, body.Position.Z);
        var to = new Vector2(predicted.Position.X, predicted.Position.Z);
        return Vector2.DistanceSquared(to, waypoint) >= Vector2.DistanceSquared(from, waypoint) && HasWayBack(feet, waypoint);
    }
}
