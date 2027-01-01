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

    // As far as a body strays before its route counts as left, it is still at the place where it stood.
    private static readonly float SamePlace = PathFollowConfig.Default.CorridorTolerance;

    private khaoz_nav_stand _stand;
    private double _nearest = double.PositiveInfinity;
    private double _idle;
    private int _offLevel;
    private bool _reported;
    private bool _wasSuspended;
    private Vector2? _plannedAgainAt;

    internal void Clear()
    {
        _nearest = double.PositiveInfinity;
        _idle = 0d;
        _offLevel = 0;
        _reported = _wasSuspended = false;
        _plannedAgainAt = null;
    }

    /// <summary>Notes that something else moved the body.</summary>
    internal void Suspend() => _wasSuspended = true;

    /// <summary>Takes the place of a body that can move, before this tick moves it.</summary>
    internal WaypointAdvice Observe(NavPath path, NavPathStands stands, int waypoint, Vector2 at, NavRouteAnswer? level,
        float dt)
    {
        khaoz_nav_stand stand = stands.Rows[waypoint].stand;
        Vector2 to = path.Waypoints[waypoint].Position;
        double dx = (double)to.X - at.X, dz = (double)to.Y - at.Y;
        double distance = dx * dx + dz * dz;
        bool another = stand.x != _stand.x || stand.z != _stand.z || stand.rank != _stand.rank;
        if (another)
        {
            _stand = stand;
            _reported = false;
        }
        // A body that was thrown back has its way to walk again. One that only trembles stays within a cell.
        bool thrown = _wasSuspended && Math.Sqrt(distance) > Math.Sqrt(_nearest) + stands.World.Frame.CellSize;
        _wasSuspended = false;
        if (another || thrown || distance < _nearest)
        {
            _nearest = distance;
            _idle = 0d;
            _offLevel = 0;
            // A new plan can lead one cell on to the next place like this one, and would do so again and again.
            if (_plannedAgainAt is { } place && Vector2.Distance(place, at) > SamePlace) _plannedAgainAt = null;
        }
        else
        {
            _idle += dt;
        }

        if (level is NavRouteAnswer.No or NavRouteAnswer.Unsure && ++_offLevel >= TicksOffLevel) Report(stands, level);
        if (_idle < PatienceSeconds) return WaypointAdvice.GoOn;
        if (_plannedAgainAt is not null)
        {
            Report(stands, level);
            return WaypointAdvice.GiveUp;
        }
        _plannedAgainAt = at;
        _idle = 0d;
        return WaypointAdvice.PlanAgain;
    }

    private void Report(NavPathStands stands, NavRouteAnswer? level)
    {
        if (_reported) return;
        _reported = true;
        stands.World.Stuck.Add(_stand, level);
    }
}
