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

    // Less than the way to the next column, so a new plan that leads one on has led to another place.
    private const float SamePlaceInCells = 0.75f;

    // The waypoints of the route at the last look, or null before the first one.
    private khaoz_nav_waypoint_stand[]? _route;
    private int _waypoint;
    private khaoz_nav_stand _stand;
    private Vector2 _at;
    private float _dt, _bound;
    private double _last, _nearest, _idle, _sincePlan;
    private (Vector2 At, bool Refused)? _plannedAgain;
    private int _offLevel;
    private bool _reported;

    internal void Clear()
    {
        _route = null;
        _plannedAgain = null;
    }

    /// <summary>Takes the place of a body that can move up to <paramref name="bound"/> metres in this tick, before it
    /// does.</summary>
    internal WaypointAdvice Observe(NavPath path, NavPathStands stands, int waypoint, Vector2 at, NavRouteAnswer? level,
        float dt, float bound)
    {
        khaoz_nav_stand stand = stands.Rows[waypoint].stand;
        Vector2 to = path.Waypoints[waypoint].Position;
        double dx = (double)to.X - at.X, dz = (double)to.Y - at.Y;
        double distance = dx * dx + dz * dz;
        float samePlace = SamePlaceInCells * stands.World.Frame.CellSize;
        bool first = _route is null;
        bool another = first || stand.x != _stand.x || stand.z != _stand.z || stand.rank != _stand.rank;
        // Farther than its own step, so something else moved it there.
        bool thrown = !first && Vector2.Distance(at, _at) > _bound + samePlace;
        if (thrown || (_route == stands.Rows && waypoint > _waypoint)) _plannedAgain = null;
        if (another) _reported = false;
        if (!first) _sincePlan += _dt;
        if (another || thrown || distance < _nearest)
        {
            _nearest = distance;
            _idle = 0d;
            _offLevel = 0;
            if (_sincePlan >= PatienceSeconds) _plannedAgain = null;
        }
        // A body that something pushed back is behind its best, but on its way again.
        else if (distance >= _last)
        {
            _idle += _dt;
        }
        (_route, _waypoint, _stand, _at, _dt, _bound, _last) = (stands.Rows, waypoint, stand, at, dt, bound, distance);

        bool refused = level is NavRouteAnswer.No or NavRouteAnswer.Unsure;
        if (refused && ++_offLevel >= TicksOffLevel) Report(stands, level);
        if (_idle < PatienceSeconds) return WaypointAdvice.GoOn;
        if (_plannedAgain is { } before && (Vector2.Distance(before.At, at) <= samePlace || (before.Refused && refused)))
        {
            Report(stands, level);
            return WaypointAdvice.GiveUp;
        }
        _plannedAgain = (at, refused);
        _nearest = distance;
        _idle = _sincePlan = 0d;
        return WaypointAdvice.PlanAgain;
    }

    private void Report(NavPathStands stands, NavRouteAnswer? level)
    {
        if (_reported) return;
        _reported = true;
        stands.World.Stuck.Add(_stand, level);
    }
}
