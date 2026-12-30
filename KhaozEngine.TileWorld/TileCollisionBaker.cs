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
        using var world = TileNativeWorld.Of(doc).HoldCurrent(catalogs);
        return TileBakeAdapter.Bake(world, doc.PlaneCount);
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

    internal static TileCollisionMap BakeManaged(TileWorldDocument doc, TileWorldCatalogs catalogs,
        Func<int, int, int, bool>? groundBlocked = null)
    {
        var map = new TileCollisionMap(doc.PlaneCount);
        foreach (TileRegion region in doc.Regions.Values)
            AddRegionWithGround(map, doc, region.Coord, groundBlocked, privateMap: true);
        foreach (TileRegion region in doc.Regions.Values)
            foreach (TileObject o in region.Objects) ApplyObject(map, catalogs, o);
        return map;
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

    internal static void RebakeManaged(TileCollisionMap map, TileWorldDocument doc, TileWorldCatalogs catalogs, TileRect dirty, int plane)
    {
        if (dirty.IsEmpty) return;
        TileRect clear = dirty.Expand(1);
        // RegionsTouching names only what the document still has, so storage it lost is looked for by coordinate.
        RegionCoord lo = RegionCoord.Of(clear.X, clear.Z), hi = RegionCoord.Of(clear.X1 - 1, clear.Z1 - 1);
        for (int rz = lo.Rz; rz <= hi.Rz; rz++)
            for (int rx = lo.Rx; rx <= hi.Rx; rx++)
            {
                var c = new RegionCoord(rx, rz);
                if (map.HasRegion(c) && doc.GetRegion(c) is null) map.RemoveRegion(c);
            }
        // The map drops writes to a region without storage, and new storage reads walkable, so it is baked in full.
        foreach (TileRegion region in doc.RegionsTouching(clear))
            if (!map.HasRegion(region.Coord)) AddRegionWithGround(map, doc, region.Coord);
        map.RequirePlane(plane);
        foreach (TileRegion region in doc.RegionsTouching(clear)) RebakeGround(map, doc, region, clear, plane);
        // Objects are gathered by their anchor's region, which can be across a seam from their footprint.
        foreach (TileRegion region in doc.RegionsTouching(clear.Expand(FootprintMargin(catalogs))))
            ApplyObjects(map, catalogs, region, clear, plane);
    }

    static void ApplyObjects(TileCollisionMap map, TileWorldCatalogs catalogs, TileRegion region, TileRect clear, int plane)
    {
        foreach (TileObject o in region.Objects)
            if (o.Plane == plane && catalogs.Archetype(o.ArchetypeId) is { } archetype &&
                TileFootprint.Of(archetype, o.X, o.Z, o.Rotation).Expand(1).Intersects(clear))
                ApplyObject(map, archetype, o);
    }

    static void RebakeGround(TileCollisionMap map, TileWorldDocument doc, TileRegion region, TileRect clear, int plane)
    {
        doc.RequirePlane(plane);
        var tiles = TileRowMask.Of(region.Coord, clear);
        Span<ulong> rows = stackalloc ulong[tiles.FarZ - tiles.Z];
        rows.Fill(tiles.Columns);
        map.WriteGround(region, plane, tiles.Z, rows);
    }

    internal static int FootprintMargin(TileWorldCatalogs catalogs)
    {
        int margin = 2;
        foreach (TileObjectArchetype archetype in catalogs.ArchetypeValues)
            margin = Math.Max(margin, Math.Max(archetype.SizeX, archetype.SizeZ));
        return margin;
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

    static TileDirection Opposite(TileDirection d) => d switch
    {
        TileDirection.W => TileDirection.E,
        TileDirection.E => TileDirection.W,
        TileDirection.N => TileDirection.S,
        TileDirection.S => TileDirection.N,
        _ => throw new ArgumentOutOfRangeException(nameof(d)),
    };

    // Storage implies derived ground, and this is the one place that holds that invariant: allocating a
    // region without its ground would leave every tile the caller did not ask about reading walkable, which
    // is the wrong direction to be wrong in. Every entry point adds regions through here.
    static void AddRegionWithGround(TileCollisionMap map, TileWorldDocument doc, RegionCoord coord,
        Func<int, int, int, bool>? groundBlocked = null, bool privateMap = false)
    {
        map.EnsureRegion(coord);
        TileRect rect = coord.Rect;
        var baked = privateMap && groundBlocked is null && RegionCoord.Of(rect.X, rect.Z) == coord
            ? map.Block(coord) : null;
        using var held = new TileCollisionFlagsView(baked);
        for (int p = 0; p < doc.PlaneCount; p++)
            if (groundBlocked is null) BakeGround(map, doc, rect, p, baked is null ? default : held.Plane(p));
            else BakeGround(map, rect, p, groundBlocked);
    }

    // The rule of a game may write a layer that a later call of it reads, so no layer is held across a call.
    static void BakeGround(TileCollisionMap map, TileRect rect, int plane, Func<int, int, int, bool> groundBlocked)
    {
        for (int z = rect.Z; z < rect.Z1; z++)
            for (int x = rect.X; x < rect.X1; x++)
                if (groundBlocked(x, z, plane)) map.Or(x, z, plane, TileCollisionFlags.Blocked);
    }

    // The tiles of one region without a material or with the blocked setting, out of one held read.
    static void BakeGround(TileCollisionMap map, TileWorldDocument doc, TileRect region, int plane, Span<ushort> baked)
    {
        int farZ = region.Z1, farX = region.X1;
        TilePlaneData? ground = doc.RegionAt(region.X, region.Z)?.Plane(plane);
        TileLayer<ushort>? underlay = ground?.Underlay;
        TileLayer<byte>? settings = ground?.Settings;
        using var materials = underlay is null ? default : underlay.Read();
        using var flags = settings is null ? default : settings.Read();
        if (underlay is null && !baked.IsEmpty)
        {
            baked.Fill((ushort)TileCollisionFlags.Blocked);
            return;
        }
        ReadOnlySpan<ushort> materialValues = materials.Values;
        ReadOnlySpan<byte> flagValues = flags.Values;
        for (int z = region.Z, i = 0; z < farZ; z++)
            for (int x = region.X; x < farX; x++, i++)
                if (underlay is null || materialValues[i] == 0 ||
                    (settings is not null && (flagValues[i] & (byte)TileSettings.Blocked) != 0))
                {
                    if (baked.IsEmpty) map.Or(x, z, plane, TileCollisionFlags.Blocked);
                    else baked[i] = (ushort)TileCollisionFlags.Blocked;
                }
    }

    static void ApplyObject(TileCollisionMap map, TileWorldCatalogs catalogs, TileObject o)
    {
        if (catalogs.Archetype(o.ArchetypeId) is { } archetype) ApplyObject(map, archetype, o);
    }

    internal static void ApplyObject(TileCollisionMap map, TileObjectArchetype a, TileObject o)
    {
        if ((uint)o.Plane >= (uint)map.PlaneCount) return;
        switch (a.CollisionKind)
        {
            case TileCollisionKind.Solid:
                TileRect fp = TileFootprint.Of(a, o.X, o.Z, o.Rotation);
                for (int z = fp.Z; z < fp.Z1; z++)
                    for (int x = fp.X; x < fp.X1; x++) map.Or(x, z, o.Plane, TileCollisionFlags.Blocked);
                break;
            case TileCollisionKind.Diagonal:
                map.Or(o.X, o.Z, o.Plane, TileCollisionFlags.Blocked);
                break;
            case TileCollisionKind.Wall:
                ApplyEdge(map, o.X, o.Z, o.Plane, WallFacing(o.Rotation));
                break;
            case TileCollisionKind.WallCorner:
                ApplyCorner(map, o);
                break;
        }
    }

    static void ApplyEdge(TileCollisionMap map, int x, int z, int plane, TileDirection facing)
    {
        map.Or(x, z, plane, EdgeFlag(facing));
        (int dx, int dz) = TileDirections.Delta(facing);
        map.Or(x + dx, z + dz, plane, EdgeFlag(Opposite(facing)));
    }

    static void ApplyCorner(TileCollisionMap map, TileObject o)
    {
        // rotation 0 NW (W+N), 1 NE (N+E), 2 SE (E+S), 3 SW (S+W)
        (TileDirection first, TileDirection second, TileCollisionFlags own, TileCollisionFlags mirror, int ddx, int ddz) = (o.Rotation & 3) switch
        {
            0 => (TileDirection.W, TileDirection.N, TileCollisionFlags.CornerNW, TileCollisionFlags.CornerSE, -1, 1),
            1 => (TileDirection.N, TileDirection.E, TileCollisionFlags.CornerNE, TileCollisionFlags.CornerSW, 1, 1),
            2 => (TileDirection.E, TileDirection.S, TileCollisionFlags.CornerSE, TileCollisionFlags.CornerNW, 1, -1),
            _ => (TileDirection.S, TileDirection.W, TileCollisionFlags.CornerSW, TileCollisionFlags.CornerNE, -1, -1),
        };
        ApplyEdge(map, o.X, o.Z, o.Plane, first);
        ApplyEdge(map, o.X, o.Z, o.Plane, second);
        map.Or(o.X, o.Z, o.Plane, own);
        map.Or(o.X + ddx, o.Z + ddz, o.Plane, mirror);
    }
}
