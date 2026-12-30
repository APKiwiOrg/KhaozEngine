using System;

namespace KhaozEngine.TileWorld;

/// <summary>Derives <see cref="TileCollisionMap"/> from settings and objects. Full bake at load, rect rebake
/// after an edit. Never authored, never persisted, and it never throws on a dangling archetype (the validator
/// reports that, an edit must not fault the map). Every bake path gives storage to the document's own regions
/// first and only then apply objects, so a footprint or a mirrored edge spilling past the edge of the authored
/// world is dropped by the map rather than opening a region nobody authored.</summary>
public static class TileCollisionBaker
{
    /// <summary>Bakes every loaded region and every plane from scratch.</summary>
    public static TileCollisionMap Bake(TileWorldDocument doc, TileWorldCatalogs catalogs)
    {
        ArgumentNullException.ThrowIfNull(doc);
        ArgumentNullException.ThrowIfNull(catalogs);
        int planes = TileBakeAdapter.PlanesToBake(doc);
        using var world = TileNativeWorld.Of(doc).HoldCurrent(catalogs);
        return TileBakeAdapter.Bake(world, planes);
    }

    /// <summary>Bakes every loaded region and plane with a caller-owned ground blocking rule, then applies the
    /// ordinary solid, diagonal, wall and wall-corner object passes unchanged. This is the safe way to build an
    /// alternate movement topology without losing placed-object collision.</summary>
    /// <param name="doc">The authored tile world whose regions and objects are baked.</param>
    /// <param name="catalogs">The catalogs that define every placed object's collision kind and footprint.</param>
    /// <param name="groundBlocked">Returns true when one authored ground tile is impassable. X and Z are absolute
    /// world tile coordinates. Plane is in the range zero through <see cref="TileWorldDocument.PlaneCount"/> minus
    /// one. It is called once for every tile and plane in every loaded document region, before objects are applied.
    /// Invocation order is not an API contract, so the callback must be deterministic and independent of earlier
    /// calls. Missing regions remain absent and therefore read as blocked.</param>
    /// <returns>A new derived collision map.</returns>
    /// <exception cref="ArgumentNullException">Any argument is null.</exception>
    public static TileCollisionMap Bake(TileWorldDocument doc, TileWorldCatalogs catalogs,
        Func<int, int, int, bool> groundBlocked)
    {
        ArgumentNullException.ThrowIfNull(doc);
        ArgumentNullException.ThrowIfNull(catalogs);
        ArgumentNullException.ThrowIfNull(groundBlocked);
        return TileBakeAdapter.Bake(doc, catalogs, groundBlocked);
    }

    /// <summary>Recomputes the dirty rect (expanded by one tile for mirrored edges) on one plane. The caller's
    /// rect must cover the FULL footprint of anything it removed, taken with <c>TileFootprint.Of</c> BEFORE the
    /// removal, because a rebake can only re-derive the tiles it clears and a deleted object is no longer there
    /// to be measured. A region the rect reaches into that the DOCUMENT no longer has loses its storage here, so
    /// it goes back to reading blocked instead of becoming walkable void.</summary>
    public static void Rebake(TileCollisionMap map, TileWorldDocument doc, TileWorldCatalogs catalogs, TileRect dirty, int plane)
    {
        ArgumentNullException.ThrowIfNull(map);
        map.ThrowIfHeld();
        ArgumentNullException.ThrowIfNull(doc);
        ArgumentNullException.ThrowIfNull(catalogs);
        using var edit = TileBakeAdapter.Stage(doc, catalogs, map, [(dirty, plane)]);
        edit?.Exchange();
    }

    /// <summary>The wall bit for one cardinal direction: W to WallW, N to WallN, E to WallE, S to WallS.</summary>
    public static TileCollisionFlags EdgeFlag(TileDirection d) => d switch
    {
        TileDirection.W => TileCollisionFlags.WallW,
        TileDirection.N => TileCollisionFlags.WallN,
        TileDirection.E => TileCollisionFlags.WallE,
        TileDirection.S => TileCollisionFlags.WallS,
        _ => throw new ArgumentOutOfRangeException(nameof(d), "edge flags exist for the four cardinal directions only"),
    };

    /// <summary>The edge a wall archetype occupies for a rotation: 0 west, 1 north, 2 east, 3 south.</summary>
    public static TileDirection WallFacing(int rotation) => (rotation & 3) switch
    {
        0 => TileDirection.W,
        1 => TileDirection.N,
        2 => TileDirection.E,
        _ => TileDirection.S,
    };
}
