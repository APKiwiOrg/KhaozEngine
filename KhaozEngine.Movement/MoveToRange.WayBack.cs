using System;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Navigation;
using static KhaozEngine.Movement.RangeApproachCore;

namespace KhaozEngine.Movement;

public sealed partial class MoveToRange
{
    // The legacy controller can open a step while settling by less than a millimetre. Use its own travel resolution.
    private const float SettledHeight = CharacterMovement.SweepTravelResolution;

    private readonly float _retrySeconds;
    private readonly record struct Refusal(Vector3 Feet, Vector3? Stand, NavPath? Path, float Left);
    private readonly record struct WayBackSoFar(int Passed, double Best, double Idle, bool PlannedAgain, bool Advanced,
        Refusal? Refused = null);

    private WayBackSoFar? _wayBack;

    // A fraction of this step keeps slow walks and excludes a slide nearly parallel to a wall.
    private static bool Gains(Vector3 feet, Vector3 to, Vector2 aim, float step)
        => Distance(feet, aim) - Distance(to, aim) > WaypointProgress.LeastPartOfAStep * step;

    private static double Distance(Vector3 feet, Vector2 aim)
    {
        double x = (double)feet.X - aim.X, z = (double)feet.Z - aim.Y;
        return Math.Sqrt(x * x + z * z);
    }

    // Retain the stand only while the feet, map and route stay the same. The follower still tracks the goal.
    private bool WaitsToRetry(Vector3 feet, float dt, float bound, out Refusal? retry)
    {
        retry = null;
        if (_wayBack is not { Refused: { } refusal } state || !ReferenceEquals(refusal.Path, _follower.ActivePath) ||
            refusal.Path is not { IsOnTheSameMap: true }) return false;
        float left = refusal.Left - dt;
        if (left > 0f)
        {
            _wayBack = state with { Refused = refusal with { Left = left } };
            return true;
        }
        if (Vector3.Distance(feet, refusal.Feet) <= WaypointProgress.LeastPartOfAStep * bound) retry = refusal;
        return false;
    }

    private bool AllowsReturn(GroundMap map, Vector3 feet, Vector2 command, in MoveState predicted,
        in MoveTuning tuning, GroundMoveContext context)
        => command != Vector2.Zero && CanStand(predicted) && map.AllowsStepBack(feet, Feet(predicted, tuning)) &&
            CanLand(predicted, tuning, context);

    private RangeSteering? WayBack<TPlanning>(in MoveState body, in MoveTuning tuning, in ReachTarget target,
        float range, bool run, float dt, GroundMoveContext context, Vector3 feet, float bound, Vector2 waypoint,
        Vector2 command, MoveState predicted, bool allowed, Refusal? retry) where TPlanning : struct
    {
        if (_navigation is not { Map: var map }) return null;
        Vector3? stand = retry is { } known ? known.Stand : map.WayBack(feet);
        int passed = _follower.WaypointsPassed;
        WayBackSoFar? prior = _wayBack;
        if (stand is null && prior is null &&
            (_follower.ActiveWaypointIndex != 0 || map.WayBack(_follower.PlannedFrom) is null)) return null;
        if (_follower.ActivePath is { IsOnTheSameMap: false }) return Hold(RangeMoveStatus.Following);

        Vector2 aim = waypoint;
        if (stand is { } place)
        {
            aim = new(place.X, place.Z);
            Vector2 back = BoundedDirection(aim - new Vector2(feet.X, feet.Z), bound);
            allowed = AllowsReturn(map, feet, command, predicted, tuning, context);
            if (back != command && (!allowed || !Gains(feet, Feet(predicted, tuning), aim, bound * command.Length())))
            {
                command = back;
                if (command != Vector2.Zero) predicted = context.Step(body, command, run, dt, tuning);
                allowed = AllowsReturn(map, feet, command, predicted, tuning, context);
            }
            if (!allowed && retry is null && WaitsForGround(body, predicted, tuning)) return Hold(RangeMoveStatus.WaitingForPath);
            if (_follower.ActivePath is { IsOnTheSameMap: false }) return Hold(RangeMoveStatus.Following);
        }

        // A change of stand can turn the body away from its old waypoint. Only the return measures this tick.
        if (prior is null) _progress?.Clear();
        double distance = Distance(feet, aim);
        WayBackSoFar state = prior ?? new(passed, distance, 0d, false, false);
        if (prior is not null && state.Refused is null)
            state = distance < state.Best ? state with { Best = distance, Idle = 0d } : state with { Idle = state.Idle + dt };

        bool expired = state.Idle >= 2 * WaypointProgress.PatienceSeconds;
        if (expired && state.Advanced && _progress is not null)
        {
            _stalled = true;
            return Hold(RangeMoveStatus.Blocked);
        }
        bool refused = state.Refused is not null;
        _wayBack = state = state with { Advanced = false, Refused = null };
        if (allowed)
        {
            Vector3 to = Feet(predicted, tuning);
            bool gains = Gains(feet, to, aim, bound * command.Length());
            if (gains || (!expired && MathF.Abs(to.Y - feet.Y) > SettledHeight))
            {
                _wayBack = state with { Advanced = gains };
                command = StopAtRange(body, tuning, target, range, run, dt, context, command, predicted, _admits);
                return Counted(body, new(command, RangeMoveStatus.Following));
            }
        }

        if (stand is null && !state.PlannedAgain && map.AllowsSegment(feet, feet))
        {
            if (_follower.ActivePath is { IsOnTheSameMap: false }) return Hold(RangeMoveStatus.Following);
            _wayBack = state with { PlannedAgain = true };
            if (IsStraightened) _straightener!.FallBackOnce();
            _follower.Reset<TPlanning>();
            return Counted(body, Hold(RangeMoveStatus.Following));
        }

        if (!refused && !expired &&
            MathF.Abs(context.Step(body, Vector2.Zero, false, dt, tuning).Position.Y - body.Position.Y) > SettledHeight)
            return Counted(body, Hold(RangeMoveStatus.Following));
        _wayBack = state with { Refused = new(retry?.Feet ?? feet, stand, _follower.ActivePath, _retrySeconds) };
        return Hold(RangeMoveStatus.Unreachable);
    }
}
