using System.Threading;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Navigation;

/// <summary>A waypoint that a mover did not get past. Without an answer the mover never came to it.</summary>
internal readonly record struct NavStuckWaypoint(khaoz_nav_stand Stand, NavRouteAnswer? Level);

/// <summary>Counts the waypoints of a path world that movers did not get past. Movers may tick side by side.</summary>
internal sealed class NavStuckWaypoints
{
    private readonly Lock _gate = new();
    private NavStuckWaypoint? _last;
    private long _count;

    internal void Add(khaoz_nav_stand stand, NavRouteAnswer? level)
    {
        lock (_gate)
        {
            _count++;
            _last = new(stand, level);
        }
    }

    /// <summary>How many there were, and the last one.</summary>
    internal (long Count, NavStuckWaypoint? Last) Read()
    {
        lock (_gate) return (_count, _last);
    }
}
