using KhaozEngine.Native.Interop;

namespace KhaozEngine.Navigation;

public sealed partial class NavPath
{
    /// <summary>The answer to a question that needs a part of the map which is not loaded.</summary>
    internal static NavPath NotLoaded { get; } = new(NavPathStatus.Unreachable, []);

    /// <summary>The answer to a question that found another map on each of its tries. It is never current.</summary>
    internal static NavPath MapChanged { get; } = new(NavPathStatus.Unreachable, []);

    /// <summary>What a route over a path world keeps beside its waypoints.</summary>
    internal NavPathStands? Stands { get; init; }

    /// <summary>Whether the map still has what the route was found on. A route over a whole map always does.</summary>
    internal bool IsCurrent => Stands is null ? !ReferenceEquals(this, MapChanged) : Stands.IsCurrent;

    /// <summary>Ends the hold on the blocks of the route.</summary>
    internal void LetGo() => Stands?.LetGo();
}

/// <summary>The stands of a route over a path world and its hold on the blocks under it.</summary>
internal sealed class NavPathStands
{
    private readonly NavPathWorld _world;
    private NavNativeHandle? _hold;
    private int _askedAt = -1;

    internal NavPathStands(NavPathWorld world, khaoz_nav_waypoint_stand[] rows, NavNativeHandle hold)
    {
        _world = world;
        _hold = hold;
        Rows = rows;
        world.Keep(hold);
    }

    internal khaoz_nav_waypoint_stand[] Rows { get; }

    /// <summary>Whether the map still has these blocks. A route stays current until the map changes.</summary>
    internal bool IsCurrent
    {
        get
        {
            if (_hold is not { } hold) return false;
            int revision = _world.Revision.Now;
            // A change that runs may still publish new blocks or sweep routes.
            if (revision == _askedAt && NavMapRevision.IsSettled(revision)) return true;
            if (_world.IsDisposed || !hold.RouteIsCurrent()) return false;
            _askedAt = revision;
            return true;
        }
    }

    internal void LetGo()
    {
        if (_hold is not { } hold) return;
        _hold = null;
        _world.LetGo(hold);
    }
}
