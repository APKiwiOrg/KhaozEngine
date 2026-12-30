using System;
using System.Collections.Generic;

namespace KhaozEngine.TileWorld;

/// <summary>A path result. <see cref="Tiles"/> are the steps AFTER the start. <see cref="Reached"/> is false
/// when the goal was unreachable within the search window and the path ends at the nearest reachable tile.</summary>
public sealed class TilePath
{
    /// <summary>The steps after the start, in walk order. Empty when the start is the goal or nothing moved.</summary>
    public IReadOnlyList<TileCoord> Tiles { get; }

    /// <summary>True when the walk ends on the requested goal tile.</summary>
    public bool Reached { get; }

    /// <summary>The last tile of the walk, or the start when there are no steps.</summary>
    public TileCoord End { get; }

    /// <summary>Wraps a step list, its reached flag, and the start the walk fell back to when it is empty.</summary>
    public TilePath(IReadOnlyList<TileCoord> tiles, bool reached, TileCoord start)
    {
        ArgumentNullException.ThrowIfNull(tiles);
        Tiles = tiles;
        Reached = reached;
        End = tiles.Count == 0 ? start : tiles[tiles.Count - 1];
    }

    /// <summary>The zero step path that already stands on its goal.</summary>
    public static TilePath Empty(TileCoord start) => new(Array.Empty<TileCoord>(), reached: true, start);
}

/// <summary>Deterministic BFS over the collision map with OSRS's rules: eight-connected through
/// <see cref="TileCollision.CanStep"/> in the fixed W, E, S, N, SW, SE, NW, NE order, bounded to a square
/// window around the start, and an unreachable goal yields the path to the nearest reachable tile (squared
/// Euclidean distance to the goal, then BFS distance, then scan order). Both heads replay identical paths for
/// identical inputs, which server-authoritative movement relies on.
/// <para><see cref="FindPath"/> and <see cref="FindPathToAny"/> run ONE expansion between them, so the step
/// rules, the window bound and the tie-breaking order cannot drift apart. Every step costs one, diagonals
/// included, so a BFS level IS a path length and the two entry points agree on which walk is shorter.</para></summary>
public static class TilePathfinder
{
    /// <summary>The default half width of the search window, in tiles.</summary>
    public const int DefaultMaxRadius = 64;

    /// <summary>The largest half width <see cref="FindPath"/> and <see cref="FindPathToAny"/> accept. The window's scratch arrays are
    /// <c>(2r + 1)^2</c> entries EACH, so this cap is already about 600 MB of allocation on one call. A radius
    /// above it is far likelier to be a unit mix-up than a search anyone meant to run.</summary>
    public const int MaxSearchRadius = 4096;

    /// <summary>Walks from <paramref name="start"/> toward <paramref name="goal"/> on <paramref name="plane"/>,
    /// which overrides the planes carried on both coords. A start standing on a Blocked tile is treated like any
    /// other start, because <see cref="TileCollision.CanStep"/> allows egress from a tile that was blocked under
    /// the agent, so the search proceeds normally rather than refusing to move. <paramref name="maxRadius"/>
    /// must be 1..<see cref="MaxSearchRadius"/>. The resulting window's near and exclusive far edges must fit
    /// signed 32-bit tile coordinates.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxRadius"/> is below 1 or above
    /// <see cref="MaxSearchRadius"/>, or the window around <paramref name="start"/> has an edge outside the signed
    /// 32-bit tile-coordinate domain.</exception>
    public static TilePath FindPath(TileCollisionMap map, int plane, TileCoord start, TileCoord goal, int agentSize = 1, int maxRadius = DefaultMaxRadius, TilePathfinderScratch? scratch = null)
    {
        ArgumentNullException.ThrowIfNull(map);
        RequireRadius(maxRadius);
        RequireRepresentableWindow(start, maxRadius);
        return TileLiveSearch.ToGoal(map, plane, start, goal, agentSize, maxRadius, scratch);
    }

    /// <summary>Walks from <paramref name="start"/> to the NEAREST of <paramref name="goals"/> in ONE search, and
    /// reports which one through <paramref name="goalIndex"/>. The answer is the one a
    /// <see cref="FindPath"/> per goal gives: same steps, and the same winner on a tie.
    /// <para>The shortest walk wins, and goals that tie on length fall to the LOWEST index in
    /// <paramref name="goals"/>, so a caller's own candidate order is the tie rule and both heads pick the same
    /// goal. The search finishes the BFS level on which the first goal is discovered, which is what makes that tie
    /// total: every goal at the winning length is known before one is chosen. A path here is the path that goal's
    /// own <see cref="FindPath"/> builds, because a cell's parent is written once at first discovery and the
    /// discovery order does not depend on which goal ends the search.</para>
    /// <para>There is NO nearest-reachable fallback, which is the one place this differs from
    /// <see cref="FindPath"/>: a goal SET has no single tile to measure nearness to. An empty list, and a list
    /// none of whose goals the window can reach, both answer a not-reached empty path with a
    /// <paramref name="goalIndex"/> of -1. A goal outside the window is simply never discovered, and a duplicated
    /// goal resolves to its lowest index.</para></summary>
    /// <param name="map">The collision map to path over.</param>
    /// <param name="plane">The plane to search on, overriding the planes carried on the coords.</param>
    /// <param name="start">The tile the agent's anchor stands on. The search window's near and exclusive far
    /// edges must fit signed 32-bit tile coordinates.</param>
    /// <param name="goals">The candidate goals, in the caller's own tie-break order.</param>
    /// <param name="agentSize">The agent's NxN footprint edge in tiles, anchored on its south-west tile.</param>
    /// <param name="maxRadius">Half width of the search window, 1..<see cref="MaxSearchRadius"/>.</param>
    /// <param name="scratch">Reusable window memory, or null to allocate one for this search.</param>
    /// <param name="goalIndex">The index in <paramref name="goals"/> of the goal walked to, or -1 when none was
    /// reached.</param>
    /// <exception cref="ArgumentNullException"><paramref name="map"/> or <paramref name="goals"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxRadius"/> is below 1 or above
    /// <see cref="MaxSearchRadius"/>, or the window around <paramref name="start"/> has an edge outside the signed
    /// 32-bit tile-coordinate domain.</exception>
    public static TilePath FindPathToAny(TileCollisionMap map, int plane, TileCoord start,
        IReadOnlyList<TileCoord> goals, int agentSize, int maxRadius, TilePathfinderScratch? scratch,
        out int goalIndex)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(goals);
        RequireRadius(maxRadius);
        RequireRepresentableWindow(start, maxRadius);
        return TileLiveSearch.ToAny(map, plane, start, goals, agentSize, maxRadius, scratch, out goalIndex);
    }

    internal static void RequireRadius(int maxRadius)
    {
        if (maxRadius < 1 || maxRadius > MaxSearchRadius)
            throw new ArgumentOutOfRangeException(nameof(maxRadius), maxRadius, $"maxRadius must be 1..{MaxSearchRadius}");
    }

    internal static void RequireRepresentableWindow(TileCoord start, int maxRadius)
    {
        long x0 = (long)start.X - maxRadius, z0 = (long)start.Z - maxRadius;
        long x1 = (long)start.X + maxRadius + 1, z1 = (long)start.Z + maxRadius + 1;
        if (x0 < int.MinValue || z0 < int.MinValue || x1 > int.MaxValue || z1 > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(start), start,
                "the search window exclusive edges must fit signed 32-bit coordinates");
    }
}

/// <summary>Reusable working memory for <see cref="TilePathfinder.FindPath"/> and
/// <see cref="TilePathfinder.FindPathToAny"/>: the window arrays and buffers that the native search borrows, kept
/// across calls so a caller that paths on a tick stops allocating them. Hand the same instance to every call on one
/// thread.
/// <para>NOT thread safe, and deliberately so: it is one mutable buffer set. A server gives each worker its own,
/// and two searches sharing one instance corrupt each other's window. It also holds its arrays for as long as it
/// lives, so a scratch sized for a huge radius keeps that memory resident.</para>
/// <para>It changes NOTHING about the walk. A scratch-fed path is byte identical to the allocating one, which
/// server-authoritative movement relies on.</para></summary>
public sealed class TilePathfinderScratch
{
    internal readonly TileLivePathScratch Live;
    internal int[] Dist => Live.Distances;
    internal byte[] Parent => Live.Parents;
    /// <summary>Null until <see cref="TilePathAdapter"/> searches here.</summary>
    internal TilePathWorkspace? Native;

    // What a multi-goal search is worth is the TOTAL across a call, so both only ever accumulate.
    internal long CellsExpanded;
    internal int SearchesRun;

    /// <summary>An empty scratch that sizes itself on its first search.</summary>
    public TilePathfinderScratch() => Live = new();

    private TilePathfinderScratch(bool borrows) => Live = new(borrows);

    /// <summary>The scratch of one search whose caller gave none.</summary>
    internal static TilePathfinderScratch OneOff() => new(borrows: true);

    /// <summary>A scratch pre-sized for searches up to <paramref name="maxRadius"/>, so the first search does not
    /// allocate either. A bigger radius later still works, growing the arrays once.</summary>
    /// <param name="maxRadius">Half width of the largest window this scratch should hold, 1..<see
    /// cref="TilePathfinder.MaxSearchRadius"/>.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxRadius"/> is outside that range.</exception>
    public TilePathfinderScratch(int maxRadius) : this()
    {
        if (maxRadius < 1 || maxRadius > TilePathfinder.MaxSearchRadius)
            throw new ArgumentOutOfRangeException(nameof(maxRadius), maxRadius, $"maxRadius must be 1..{TilePathfinder.MaxSearchRadius}");
        int side = 2 * maxRadius + 1;
        Live.Reserve(side * side, 64);
        Live.ReserveTargets(64);
    }

    /// <summary>Window cells this scratch can hold without growing, <c>(2r + 1)^2</c> for the radius it was sized
    /// to and 0 for one that has never searched.</summary>
    public int Capacity => Live.Distances.Length;

    internal void ClearCounters()
    {
        CellsExpanded = 0;
        SearchesRun = 0;
    }

    /// <summary>Makes room for a new window of this many cells, which gives up the walk of an earlier native search.</summary>
    internal void Reserve(int cells)
    {
        Live.Reserve(cells, 0);
        Native?.Active = default;
    }
}
