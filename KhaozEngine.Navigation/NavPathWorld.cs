using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Navigation;

/// <summary>A block of a path world, counted from its origin.</summary>
internal readonly record struct NavBlockPlace(int X, int Z);

/// <summary>What a change does to the blocks that are loaded, which only the loader knows.</summary>
internal enum NavBlockChange : byte
{
    /// <summary>It only loads blocks that were not there, or takes some away.</summary>
    LoadsOrRemoves,

    /// <summary>It replaces blocks that are loaded, so it can open a way.</summary>
    Replaces,
}

/// <summary>Where the columns of a path world lie. The edge is in metres.</summary>
internal readonly record struct NavWorldFrame(float CellSize, float OriginX, float OriginZ, khaoz_nav_world_edge Edge)
{
    /// <summary>A block has 64 columns on each side.</summary>
    internal const int BlockShift = 6;

    private const int BlockSide = 1 << BlockShift;

    /// <summary>Reaches the outer columns of a block from its middle, and none beside it.</summary>
    internal float InnerExtent => (BlockSide / 2 - 0.25f) * CellSize;

    /// <summary>The column at the low corner of the edge.</summary>
    internal (int X, int Z) First => (Column(Edge.min_x, OriginX), Column(Edge.min_z, OriginZ));

    /// <summary>The column of a point, counted from the edge as a search does.</summary>
    internal (int X, int Z) ColumnOf(float x, float z)
    {
        (int firstX, int firstZ) = First;
        return (firstX + (int)MathF.Floor((x - Edge.min_x) / CellSize), firstZ + (int)MathF.Floor((z - Edge.min_z) / CellSize));
    }

    internal Vector3 MiddleOf(NavBlockPlace place, float height) => new(
        OriginX + (place.X * BlockSide + BlockSide / 2) * CellSize, height,
        OriginZ + (place.Z * BlockSide + BlockSide / 2) * CellSize);

    /// <summary>The columns along one axis whose middle lies within a distance of a point, and one more column. The
    /// last one is below the first when there are none.</summary>
    internal (int First, int Last) ColumnsWithin(float centre, float distance, int? own, bool alongX)
    {
        (float low, float high) = alongX ? (Edge.min_x, Edge.max_x) : (Edge.min_z, Edge.max_z);
        int edge = alongX ? First.X : First.Z;
        int count = (int)Math.Ceiling(((double)high - low) / CellSize);
        int first = (int)Math.Clamp(Math.Floor(((double)centre - distance - low) / CellSize), 0d, count);
        int last = (int)Math.Clamp(Math.Floor(((double)centre + distance - low) / CellSize), -1d, count - 1d);
        float cell = CellSize;
        while (first <= last && !Within(first)) first++;
        while (last >= first && !Within(last)) last--;
        (first, last) = (first + edge, last + edge);
        if (own is not { } column || column < edge || column >= edge + count) return (first, last);
        return first > last ? (column, column) : (Math.Min(first, column), Math.Max(last, column));

        bool Within(int at) => Math.Abs((double)(low + (at + 0.5f) * cell) - centre) <= distance;
    }

    private int Column(float edge, float origin) => (int)Math.Round(((double)edge - origin) / CellSize);
}

/// <summary>Owns a path world: its blocks, what its movers ask for and the routes that hold blocks. The loader changes
/// it from its own thread while the tick asks.</summary>
internal sealed class NavPathWorld : IDisposable
{
    private const int SmallestSweep = 256;

    private readonly NavNativeHandle _world;
    private readonly HashSet<NavBlockPlace> _wanted = [];
    private readonly HashSet<ulong> _routes = [];
    private readonly List<WeakReference<NavNativeHandle>> _drops = [];
    private int _sweepAt = SmallestSweep;
    private int _forgetAt = SmallestSweep;
    private long _edits;

    /// <param name="world">The native world, which this owner releases.</param>
    /// <param name="frame">Where its columns lie.</param>
    /// <param name="blockLimit">The most blocks that one question may need, zero for the native default.</param>
    internal NavPathWorld(NavNativeHandle world, NavWorldFrame frame, uint blockLimit = 0)
    {
        _world = world;
        Frame = frame;
        BlockLimit = blockLimit;
    }

    internal NavWorldFrame Frame { get; }

    internal uint BlockLimit { get; }

    /// <summary>Counts the changes, so a question asks again after one and an answer is known to belong to one map.</summary>
    internal NavMapRevision Revision { get; } = new();

    /// <summary>Counts the changes that replaced blocks, so a question that waits for a block hears of a way that opened.</summary>
    internal long Edits => Volatile.Read(ref _edits);

    /// <summary>Where movers did not get past a waypoint.</summary>
    internal NavStuckWaypoints Stuck { get; } = new();

    /// <summary>The searches that whole questions take turns with.</summary>
    internal ConcurrentBag<NavNativeSearch> Searches { get; } = [];

    internal bool IsDisposed => _world.IsClosed;

    internal void RequireLive()
    {
        if (IsDisposed)
            NavNativeStatus.ThrowIfFailed((int)khaoz_status_code.KHAOZ_ERROR_STALE_HANDLE, "world");
    }

    internal NavNativeHandle View(uint body, uint excludedAreas) => _world.ForBody(body, excludedAreas);

    internal NavNativeSearch TakeSearch()
        => Searches.TryTake(out NavNativeSearch? free) ? free : new NavNativeSearch();

    internal void ReturnSearch(NavNativeSearch search)
    {
        lock (Searches)
        {
            if (IsDisposed || !search.TrySettle()) search.Dispose();
            else Searches.Add(search);
        }
    }

    /// <summary>Adds, replaces and removes blocks at once. A refusal leaves everything as it was.</summary>
    internal khaoz_nav_refusal Change(ReadOnlySpan<ulong> blocks, ReadOnlySpan<khaoz_nav_block_place> remove,
        NavBlockChange kind)
    {
        using NavMapRevision.Running change = Revision.BeginChange();
        khaoz_nav_refusal refusal = _world.Change(blocks, remove);
        // A route lets its blocks go when its mover asks again. An idle or discarded mover may never ask.
        if (refusal.reason == (uint)khaoz_nav_piece_reason.KHAOZ_NAV_PIECE_REASON_OLD_BLOCKS && SweepRoutes())
            refusal = _world.Change(blocks, remove);
        if (refusal.present != 0) return refusal;
        // After the publication, so a question that knew the older count asks once too often and never too seldom.
        if (kind == NavBlockChange.Replaces) Volatile.Write(ref _edits, _edits + 1);
        if (RouteCount >= _sweepAt) SweepRoutes();
        return refusal;
    }

    /// <summary>Notes that a mover waits for a block.</summary>
    internal void Want(NavBlockPlace place)
    {
        lock (_wanted) _wanted.Add(place);
    }

    /// <summary>Hands over the blocks that movers waited for since the last call, each once.</summary>
    internal void TakeWanted(List<NavBlockPlace> places)
    {
        lock (_wanted)
        {
            places.AddRange(_wanted);
            _wanted.Clear();
        }
    }

    internal void Keep(NavNativeHandle route)
    {
        lock (_routes) _routes.Add(route.Token);
    }

    internal void LetGo(NavNativeHandle route)
    {
        lock (_routes) _routes.Remove(route.Token);
        route.Dispose();
    }

    /// <summary>Notes the hold of a body on its way down, to end it with the world. False when that is gone.</summary>
    internal bool KeepDrop(NavNativeHandle drop)
    {
        lock (_drops)
        {
            if (IsDisposed) return false;
            if (_drops.Count >= _forgetAt)
            {
                _drops.RemoveAll(static held => !held.TryGetTarget(out NavNativeHandle? drop) || drop.IsClosed);
                _forgetAt = Math.Max(SmallestSweep, 2 * _drops.Count);
            }
            _drops.Add(new(drop));
            return true;
        }
    }

    private int RouteCount
    {
        get { lock (_routes) return _routes.Count; }
    }

    /// <summary>Asks every route whether it is current, which frees the blocks of those that are not.</summary>
    private bool SweepRoutes()
    {
        ulong[] routes;
        lock (_routes) routes = [.. _routes];
        bool freed = false;
        foreach (ulong route in routes)
        {
            if (NavNativeHandle.RouteIsCurrent(route) is not { } current)
            {
                // Its mover was thrown away with the hold, and the collector has released it.
                lock (_routes) _routes.Remove(route);
                continue;
            }
            freed |= !current;
        }
        _sweepAt = Math.Max(SmallestSweep, 2 * RouteCount);
        return freed;
    }

    public void Dispose()
    {
        using NavMapRevision.Running change = Revision.BeginChange();
        lock (Searches)
        {
            if (IsDisposed) return;
            _world.Dispose();
            while (Searches.TryTake(out NavNativeSearch? search)) search.Dispose();
        }
        lock (_drops)
        {
            foreach (WeakReference<NavNativeHandle> held in _drops)
                if (held.TryGetTarget(out NavNativeHandle? drop)) drop.Dispose();
            _drops.Clear();
        }
    }
}
