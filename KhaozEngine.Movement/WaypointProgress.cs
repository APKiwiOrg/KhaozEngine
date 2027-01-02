using System;
using System.Numerics;
using KhaozEngine.Native.Interop;
using KhaozEngine.Navigation;

namespace KhaozEngine.Movement;

/// <summary>What a body that gets no nearer to its waypoint does next.</summary>
internal enum WaypointAdvice : byte
{
    GoOn,
    PlanAgain,
    GiveUp,
}

/// <summary>Whether a mover over a path world gets nearer to the waypoint in front of it.</summary>
internal sealed class WaypointProgress
{
    // Six default replan cooldowns, so what the follower mends by itself comes first, and still short for a watcher.
    internal const double PatienceSeconds = 3d;

    // A body that turns around on its waypoint once or twice before the map says yes is not worth a report.
    internal const int TicksOffLevel = 30;

    // In metres. A body at rest trembles by less, and every walk comes that much nearer.
    private const double LeastGain = 0.01d;

    // Less than the way to the next column, so a new plan that leads one on has led to another place.
    private const float SamePlaceInCells = 0.75f;

    // Less of its own step is no way that a body makes.
    internal const double LeastPartOfAStep = 0.01d;

    private bool _looked;
    private int _passed;
    private khaoz_nav_stand _stand;
    private Vector2 _at, _step, _idleFrom;
    private float _dt;
    private double _nearest, _idle, _sincePlan;

    // A new plan does not start it anew, so a place that the body comes to now and then is a gain only once.
    private double _nearestEver;
    private (Vector2 At, bool Refused)? _plannedAgain;
    private int _offLevel;
    private bool _reported;

    internal void Clear()
    {
        _looked = false;
        _plannedAgain = null;
    }

    /// <summary>Takes the place of a body that can move and has passed so many waypoints, before this tick moves it by
    /// <paramref name="step"/>.</summary>
    internal WaypointAdvice Observe(NavPath path, NavPathStands stands, int waypoint, int passed, Vector2 at,
        NavRouteAnswer? level, float dt, Vector2 step)
    {
        khaoz_nav_stand stand = stands.Rows[waypoint].stand;
        Vector2 to = path.Waypoints[waypoint].Position;
        double distance = Distance(to, at);
        float samePlace = SamePlaceInCells * stands.World.Frame.CellSize;
        bool first = !_looked;
        bool another = first || stand.x != _stand.x || stand.z != _stand.z || stand.rank != _stand.rank;
        // Too far beside its own step, so something else moved it there.
        bool thrown = !first && BesideTheStep(at - _at) > samePlace;
        // A new plan can begin with a waypoint right under the body, which passes it anew without a step.
        bool passes = !first && passed != _passed && Vector2.Distance(at, _idleFrom) >= LeastGain;
        if (thrown || passes) _plannedAgain = null;
        if (another || thrown) _nearest = _nearestEver = distance;
        if (another)
        {
            _offLevel = 0;
            _reported = false;
        }
        _sincePlan += _dt;
        if (distance <= _nearestEver - LeastGain)
        {
            _nearestEver = distance;
            if (_sincePlan >= PatienceSeconds) _plannedAgain = null;
        }
        // A new plan can begin with another waypoint each time, and gives a body that stays where it is no time back.
        bool elsewhere = another && Vector2.Distance(at, _idleFrom) > samePlace;
        if (first || thrown || passes || elsewhere || distance <= _nearest - LeastGain)
        {
            _nearest = distance;
            _idleFrom = at;
            _idle = 0d;
            _offLevel = 0;
        }
        // A body that something pushed back is behind its best, but on its way again. One that slides along something
        // comes ever less nearer, and never stops doing so.
        else if (Distance(to, _at) - distance <= LeastPartOfAStep * _step.Length())
        {
            _idle += _dt;
        }
        (_looked, _passed, _stand, _at, _step, _dt) = (true, passed, stand, at, step, dt);

        bool refused = level is NavRouteAnswer.No or NavRouteAnswer.Unsure;
        if (refused && ++_offLevel >= TicksOffLevel) Report(stands, level);
        if (_idle < PatienceSeconds) return WaypointAdvice.GoOn;
        if (_plannedAgain is { } before && (Vector2.Distance(before.At, at) <= samePlace || (before.Refused && refused)))
        {
            Report(stands, level);
            return WaypointAdvice.GiveUp;
        }
        // One that was carried here in that time has not stood here for it yet.
        bool stood = refused || Vector2.Distance(at, _idleFrom) <= samePlace + step.Length();
        _plannedAgain = stood ? (at, refused) : null;
        _idleFrom = at;
        _nearest = distance;
        _idle = _sincePlan = 0d;
        return WaypointAdvice.PlanAgain;
    }

    // An obstacle can end a step at any place of it.
    private float BesideTheStep(Vector2 moved)
    {
        float length = _step.LengthSquared();
        float part = length > 0f ? Math.Clamp(Vector2.Dot(moved, _step) / length, 0f, 1f) : 0f;
        return Vector2.Distance(moved, part * _step);
    }

    private static double Distance(Vector2 to, Vector2 from)
    {
        double x = (double)to.X - from.X, z = (double)to.Y - from.Y;
        return Math.Sqrt(x * x + z * z);
    }

    private void Report(NavPathStands stands, NavRouteAnswer? level)
    {
        if (_reported) return;
        _reported = true;
        stands.World.Stuck.Add(_stand, level);
    }
}
