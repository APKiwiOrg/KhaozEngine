using System;
using System.Collections.Generic;

namespace KhaozEngine.TileWorld;

/// <summary>One water body of one region-plane: its tiles as disjoint world tile rects and the height its still
/// surface sits at.</summary>
/// <param name="Rects">The body's tiles as disjoint world tile rects, far edges exclusive, in the order the row scan
/// opens them.</param>
/// <param name="SurfaceY">The still-water height in metres, <see cref="TileWaterBodies.SurfaceDropMetres"/> under the
/// body's rim.</param>
public readonly record struct TileWaterBody(IReadOnlyList<TileRect> Rects, float SurfaceY);

/// <summary>The GPU-free water body rule: which tiles are water, how a region-plane's water splits into 4-connected
/// bodies, how each body is cut into DISJOINT rectangles, and where its surface sits. The water render planes and
/// anything that needs to know where water is (wading, for one) read the same bodies.
/// <para>Water is authored as ground, not placed: a tile is water when its UNDERLAY material has
/// <see cref="GroundMaterialKind.Water"/>, and the author sinks the bed by lowering the corner heights. Only the
/// underlay counts. An overlay drawn in a water material is a puddle-shaped decoration on ordinary ground and gets no
/// surface, because an overlay cuts a fraction of a tile and a surface over a fraction of a tile has no rim to take
/// its height from.</para>
/// <para>Bodies are clipped to the region being collected. Each clipped piece takes its own rim, read from the
/// corners of its own rects, so a body crossing a region border can sit at a different height either side.</para></summary>
public static class TileWaterBodies
{
    /// <summary>How far under the body's rim the surface sits, in metres. The rim is the highest corner the body
    /// touches, which is where it meets its bank, so the surface has to sit just under it or the water would
    /// spill over the lip it is contained by.</summary>
    public const float SurfaceDropMetres = 0.02f;

    /// <summary>True when a tile is water: it draws at all (<see cref="TileGroundTriangles.IsDrawable"/>) and its
    /// underlay material is a water material. A NoDraw tile (a hole the ground skips) is never water, because water
    /// over a hole has no bed under it.</summary>
    /// <param name="document">The world the tile is read from.</param>
    /// <param name="catalogs">The catalogs the underlay id is resolved against.</param>
    /// <param name="worldX">The tile's world x.</param>
    /// <param name="worldZ">The tile's world z.</param>
    /// <param name="plane">The plane.</param>
    /// <returns>True for a water tile.</returns>
    public static bool IsWater(TileWorldDocument document, TileWorldCatalogs catalogs, int worldX, int worldZ, int plane)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(catalogs);
        document.RequirePlane(plane);
        using var hold = TileNativeWorld.Of(document).HoldCurrent(catalogs);
        return TileNativeWater.IsWater(hold, new(worldX, worldZ, plane));
    }

    /// <summary>Every water body one region-plane holds, in a deterministic order: bodies in discovery order from the
    /// region's south-west corner, and each body's rectangles in the order the row scan opens them.</summary>
    /// <param name="document">The world the tiles and corner heights are read from.</param>
    /// <param name="catalogs">The catalogs the underlay ids are resolved against.</param>
    /// <param name="region">The region whose 64x64 tiles are scanned. Bodies are clipped to it.</param>
    /// <param name="plane">The plane within that region.</param>
    /// <returns>The bodies with world tile rects, empty when the region-plane holds no water.</returns>
    public static IReadOnlyList<TileWaterBody> Collect(TileWorldDocument document, TileWorldCatalogs catalogs,
                                                       RegionCoord region, int plane)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(catalogs);
        document.RequirePlane(plane);
        using var hold = TileNativeWorld.Of(document).HoldCurrent(catalogs);
        return TileNativeWater.Collect(hold, region, plane);
    }

    /// <summary>The 4-connected components of a mask, each already cut into disjoint rectangles by
    /// <see cref="Rectangles"/>. Components are discovered row by row from index (0, 0), so the order is a pure
    /// function of the mask.</summary>
    /// <param name="mask">Cells indexed <c>[x, z]</c>, true where the cell belongs to a body.</param>
    /// <returns>One rectangle list per component, in discovery order.</returns>
    public static IReadOnlyList<IReadOnlyList<TileRect>> Components(bool[,] mask)
    {
        ArgumentNullException.ThrowIfNull(mask);
        return TileNativeWater.Components(mask);
    }

    /// <summary>Cuts a mask into disjoint rectangles by the greedy row-run merge: each row's maximal runs of set
    /// cells either EXTEND the rectangle directly below them when the x span is identical, or open a new one.
    /// Deterministic, and pinned by tests rather than left to the implementation, because the plane count a body
    /// costs the water pass is exactly the count this returns.
    /// <para>Connectivity is not consulted, so the rectangles of several bodies come back in one scan order, and
    /// <see cref="Components"/> groups them by body. No rectangle spans two bodies, because identical runs in
    /// adjacent rows touch.</para></summary>
    /// <param name="mask">Cells indexed <c>[x, z]</c>, true where the cell is covered.</param>
    /// <returns>The rectangles, in the order the row scan opens them, together covering exactly the set cells.</returns>
    public static IReadOnlyList<TileRect> Rectangles(bool[,] mask)
    {
        ArgumentNullException.ThrowIfNull(mask);
        return TileNativeWater.Rectangles(mask);
    }
}
