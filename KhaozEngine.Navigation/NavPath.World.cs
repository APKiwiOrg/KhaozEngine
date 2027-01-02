using System;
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

    /// <summary>Whether no change ran since the route was last found current.</summary>
    internal bool IsOnTheSameMap => Stands is null || Stands.IsOnTheSameMap;

    /// <summary>Asks the map a question that belongs to this route. False when the answer is worth nothing.</summary>
    internal bool TryAsk<TQuestion>(ref TQuestion question) where TQuestion : struct, INavRouteQuestion
    {
        if (Stands is not null) return Stands.TryAsk(ref question);
        question.Ask();
        return true;
    }

    /// <summary>Ends the hold on the blocks of the route.</summary>
    internal void LetGo() => Stands?.LetGo();
}

/// <summary>One native question whose answer only counts on the map that a route was found on.</summary>
internal interface INavRouteQuestion
{
    /// <summary>Asks and keeps the answer. The map may change around the call, which then asks once more.</summary>
    void Ask();
}

/// <summary>The stands of a route over a path world and its hold on the blocks under it.</summary>
internal sealed class NavPathStands
{
    private readonly NavPathWorld _world;
    private NavNativeHandle? _hold;
    private long _askedAt = -1;

    internal NavPathStands(NavPathWorld world, khaoz_nav_waypoint_stand[] rows, NavNativeHandle hold)
    {
        _world = world;
        _hold = hold;
        Rows = rows;
        world.Keep(hold);
    }

    internal NavPathWorld World => _world;

    internal khaoz_nav_waypoint_stand[] Rows { get; }

    /// <summary>Whether the route was found with missing blocks taken for closed ground.</summary>
    internal bool ClosesMissing { get; init; }

    /// <summary>Whether the map still has these blocks. A route stays current until the map changes.</summary>
    internal bool IsCurrent => IsCurrentAt(_world.Revision.Now);

    internal bool IsOnTheSameMap => _world.Revision.IsStill(_askedAt);

    /// <summary>Asks at a revision where the route is current and no change runs, and once more when the map did not
    /// stay so. False when that failed too, or when the route is no longer current.</summary>
    internal bool TryAsk<TQuestion>(ref TQuestion question) where TQuestion : struct, INavRouteQuestion
    {
        for (int tries = 0; tries < 2; tries++)
        {
            long before = _world.Revision.Now;
            if (!NavMapRevision.IsSettled(before)) continue;
            if (!IsCurrentAt(before)) return false;
            question.Ask();
            // The native side takes its list under a lock, so this read cannot move ahead of that.
            if (_world.Revision.Now == before) return true;
        }
        return false;
    }

    /// <summary>A hold of its own on some blocks of the route, or null when the route has let them go.</summary>
    internal NavNativeHandle? HoldDrop(ReadOnlySpan<khaoz_nav_block_place> places) => _hold?.HoldDrop(places);

    private bool IsCurrentAt(long revision)
    {
        if (_hold is not { } hold) return false;
        // A change that runs may still publish new blocks or sweep routes.
        if (revision == _askedAt && NavMapRevision.IsSettled(revision)) return true;
        if (_world.IsDisposed || !hold.RouteIsCurrent()) return false;
        _askedAt = revision;
        return true;
    }

    internal void LetGo()
    {
        if (_hold is not { } hold) return;
        _hold = null;
        _world.LetGo(hold);
    }
}
