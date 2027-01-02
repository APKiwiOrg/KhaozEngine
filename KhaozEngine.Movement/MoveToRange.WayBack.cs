using System;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Navigation;
using KhaozEngine.Primitives;
using static KhaozEngine.Movement.RangeApproachCore;

namespace KhaozEngine.Movement;

public sealed partial class MoveToRange
{
    // The legacy controller can open a step while settling by less than a millimetre. Use its own travel resolution.
    private const float SettleResolution = CharacterMovement.SweepTravelResolution;

    private readonly float _retrySeconds;
    private readonly record struct Refusal(Vector3 Feet, Vector3? Stand, NavPath? Path, float Left, Vector2 LastAim, bool Direct);
    private readonly record struct ReturnAim(Vector2 Position, NavPath Path);
    private readonly record struct WayBackSoFar(int Passed, double Best, double Idle, bool PlannedAgain, bool Advanced,
        Refusal? Refused = null, ReturnAim? Aim = null);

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
    private bool WaitsToRetry(float dt, out Refusal? retry)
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
        retry = refusal;
        return false;
    }

    // A mover has no body id. The same feet must choose the same first retry on every machine.
    private float FirstWait(Vector3 feet)
    {
        static uint Bits(float value) => value == 0f ? 0u : BitConverter.SingleToUInt32Bits(value);
        uint place = StableHash.Mix(Bits(feet.X), Bits(feet.Y), Bits(feet.Z));
        return _retrySeconds * (1f + StableHash.ToUnitFloat(place));
    }

    private Vector3? ReturnStand(Vector3 feet, Refusal? retry, ref Vector2 toward)
    {
        if (_wayBack is not { } back || _navigation is not { Map: var map }) return null;
        if (retry is { } same)
        {
            toward = same.Direct && same.Stand is { } place ? new(place.X, place.Z) : same.LastAim;
            return same.Stand;
        }
        if (back.Aim is not { } kept) return null;
        if (ReferenceEquals(kept.Path, _follower.ActivePath) && map.WayBack(feet) is { } here)
        {
            toward = kept.Position;
            return here;
        }
        _wayBack = back with { Aim = null };
        return null;
    }

    private bool AllowsReturn(GroundMap map, Vector3 feet, Vector2 command, in MoveState predicted,
        in MoveTuning tuning, GroundMoveContext context)
        => command != Vector2.Zero && CanStand(predicted) && map.AllowsStepBack(feet, Feet(predicted, tuning)) &&
            CanLand(predicted, tuning, context);

    private RangeSteering? WayBack<TPlanning>(in MoveState body, in MoveTuning tuning, in ReachTarget target,
        float range, bool run, float dt, GroundMoveContext context, Vector3 feet, float bound, Vector2 waypoint,
        Vector2 command, MoveState predicted, bool allowed, Refusal? retry, Vector3? stand) where TPlanning : struct
    {
        if (_navigation is not { Map: var map }) return null;
        if (stand is null && retry is null) stand = map.WayBack(feet);
        int passed = _follower.WaypointsPassed;
        WayBackSoFar? prior = _wayBack;
        if (stand is null && prior is null &&
            (_follower.ActiveWaypointIndex != 0 || map.WayBack(_follower.PlannedFrom) is null)) return null;
        if (_follower.ActivePath is { IsOnTheSameMap: false }) return Hold(RangeMoveStatus.Following);

        Vector2 aim = waypoint, toward = waypoint;
        if (stand is { } place)
        {
            aim = new(place.X, place.Z);
            Vector2 back = BoundedDirection(aim - new Vector2(feet.X, feet.Z), bound);
            allowed = AllowsReturn(map, feet, command, predicted, tuning, context);
            if (retry is null && back != command && (!allowed || !Gains(feet, Feet(predicted, tuning), aim, bound * command.Length())))
            {
                toward = aim;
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
        if (prior is not null && state.Refused is null && !_follower.WaitsForItsTurn)
            state = state.Advanced && distance < state.Best
                ? state with { Best = distance, Idle = 0d }
                : state with { Idle = state.Idle + dt };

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
            float step = bound * command.Length();
            bool gains = Gains(feet, to, aim, step) && (retry is not { } rest || Gains(rest.Feet, to, aim, step));
            // A shake can put the body just above its support. Landing back there is no lift.
            float height = prior?.Refused is { } stopped
                ? to.Y - MathF.Max(stopped.Feet.Y, feet.Y) : MathF.Abs(to.Y - feet.Y);
            if (gains || (!expired && height > SettleResolution))
            {
                ReturnAim? kept = stand is not null && _follower.ActivePath is { } path
                    ? new(toward, path) : null;
                _wayBack = state with { Advanced = gains, Aim = kept };
                command = StopAtRange(body, tuning, target, range, run, dt, context, command, predicted, _admits);
                return Counted(body, new(command, RangeMoveStatus.Following));
            }
        }

        if (stand is null && !state.PlannedAgain && map.AllowsSegment(feet, feet))
        {
            if (_follower.ActivePath is { IsOnTheSameMap: false }) return Hold(RangeMoveStatus.Following);
            _wayBack = state with { PlannedAgain = true };
            if (IsStraightened) _straightener!.FallBackOnce();
            _follower.PlanAnew<TPlanning>();
            return Counted(body, Hold(RangeMoveStatus.Following));
        }

        if (!refused && !expired &&
            Vector3.Distance(context.Step(body, Vector2.Zero, false, dt, tuning).Position, body.Position) > SettleResolution)
            return Counted(body, Hold(RangeMoveStatus.Following));
        float wait = refused ? _retrySeconds : FirstWait(feet);
        Refusal next = retry is { } old ? old with { Left = wait, Direct = !old.Direct }
            : new(feet, stand, _follower.ActivePath, wait, waypoint, false);
        _wayBack = state with { Aim = null, Refused = next };
        return Hold(RangeMoveStatus.Unreachable);
    }
}
