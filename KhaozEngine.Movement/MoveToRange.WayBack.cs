using System;
using System.Numerics;
using KhaozEngine.Locomotion;
using static KhaozEngine.Movement.RangeApproachCore;

namespace KhaozEngine.Movement;

public sealed partial class MoveToRange
{
    private enum WayBackTry : byte
    {
        None,
        Wait,
        NewRoute,
        RawRoute,
        NothingLeft,
    }

    /// <summary>What a body did on its way back so far. It counts until the body passes a waypoint.</summary>
    private readonly record struct WayBackSoFar(int Passed, float Lowest, float Highest, bool PlannedAgain)
    {
        // In metres. What counts as no difference for a body that stands.
        private const float SameHeight = 0.001f;

        /// <summary>Whether the body was never at this height. It can come to a new one only so often, so a body that
        /// goes up and down does not go on for ever.</summary>
        internal bool IsNew(float height) => height < Lowest - SameHeight || height > Highest + SameHeight;
    }

    private WayBackSoFar? _wayBack;

    // Ends a tick without a step. On a way back with nothing left to try the next ticks would be refused too, so it is none.
    private RangeSteering StandsStill<TPlanning>(in MoveState body, in MoveTuning tuning, GroundMoveContext context,
        Vector3 feet, float dt, float bound, bool refused) where TPlanning : struct
    {
        WayBackTry next = NextTry(body, tuning, context, feet, dt);
        if (next == WayBackTry.NothingLeft) return Hold(RangeMoveStatus.Unreachable);
        RangeSteering steering = Steered<TPlanning>(body, dt, bound, Hold(RangeMoveStatus.Following));
        if (next == WayBackTry.NewRoute) _follower.PlanAnew<TPlanning>();
        else if (next == WayBackTry.RawRoute || (next == WayBackTry.None && refused)) FallBackToRawRoute<TPlanning>();
        return steering;
    }

    private WayBackTry NextTry(in MoveState body, in MoveTuning tuning, GroundMoveContext context, Vector3 feet, float dt)
    {
        if (!IsOnItsWayBack(feet)) return WayBackTry.None;
        // The next tick checks the route against the map as it is then, with the ground around its start.
        if (_follower.ActivePath is { IsOnTheSameMap: false }) return WayBackTry.Wait;
        WayBackSoFar back = SoFar(feet);
        // The controller can still lift or lower a body that takes no step, and from there the answer can be another.
        if (back.IsNew(Feet(context.Step(body, Vector2.Zero, false, dt, tuning), tuning).Y)) return WayBackTry.Wait;
        if (PlansTheSame(feet)) return IsStraightened ? WayBackTry.RawRoute : WayBackTry.NothingLeft;
        // Something can push a body on every tick.
        if (back.PlannedAgain && !_follower.MayPlan) return WayBackTry.Wait;
        _wayBack = back with { PlannedAgain = true };
        return WayBackTry.NewRoute;
    }

    // It begins where the body may not stand. One that comes to where it may stand before it passes its first stand gets
    // one new route from there.
    private bool IsOnItsWayBack(Vector3 feet)
        => Hangs(feet) || (_follower.ActiveWaypointIndex == 0 && Hangs(_follower.PlannedFrom)) ||
            (_wayBack is { PlannedAgain: true } back && back.Passed == _follower.WaypointsPassed && PlansTheSame(feet));

    private bool Hangs(Vector3 feet) => _navigation?.Map.WayBack(feet) is not null;

    // Whether a new route from here would begin with the same stand, and with the same need to go back to it.
    private bool PlansTheSame(Vector3 feet)
        => _navigation is { Map: var map } && map.SharesStart(_follower.PlannedFrom, feet) &&
            map.SharesStart(feet, _follower.PlannedFrom);

    private WayBackSoFar SoFar(Vector3 feet)
    {
        WayBackSoFar back = _wayBack is { } known && known.Passed == _follower.WaypointsPassed
            ? known : new(_follower.WaypointsPassed, feet.Y, feet.Y, PlannedAgain: false);
        _wayBack = back = back with { Lowest = MathF.Min(back.Lowest, feet.Y), Highest = MathF.Max(back.Highest, feet.Y) };
        return back;
    }

    // A live shape can stop a step back that the map allows. One that only lifts the body still leads on.
    private bool LeadsNowhere(Vector3 feet, Vector3 to, Vector2 waypoint, float step)
    {
        float nearer = Vector2.Distance(waypoint, new(feet.X, feet.Z)) - Vector2.Distance(waypoint, new(to.X, to.Z));
        return nearer <= (float)WaypointProgress.LeastPartOfAStep * step && IsOnItsWayBack(feet) && !SoFar(feet).IsNew(to.Y);
    }
}
