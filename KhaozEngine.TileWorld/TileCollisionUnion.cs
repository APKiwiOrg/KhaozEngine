using System;
using System.Collections.Generic;

namespace KhaozEngine.TileWorld;

/// <summary>One rebake for many areas, which joins their dirty tiles and reads each loaded region once.</summary>
internal sealed class TileCollisionUnion(TileCollisionMap map, TileWorldDocument doc, TileWorldCatalogs catalogs)
{
    /// <summary>How often the areas have to read each loaded region before joining them pays.</summary>
    const int SavedReadings = 32;

    readonly record struct Window(RegionCoord First, RegionCoord Last)
    {
        internal long Count => (Last.Rx - First.Rx + 1L) * (Last.Rz - First.Rz + 1L);

        internal static Window Of(TileRect rect) =>
            new(RegionCoord.Of(rect.X, rect.Z), RegionCoord.Of(rect.X1 - 1, rect.Z1 - 1));

        internal bool Contains(RegionCoord c) =>
            c.Rx >= First.Rx && c.Rx <= Last.Rx && c.Rz >= First.Rz && c.Rz <= Last.Rz;
    }

    readonly Dictionary<(RegionCoord Region, int Plane), ulong[]> _dirty = [];
    TileRect _box;

    /// <summary>Rebakes all areas at once, or returns false when they have to be rebaked one by one.</summary>
    internal static bool TryRebake(TileCollisionMap map, TileWorldDocument doc, TileWorldCatalogs catalogs,
        IReadOnlyList<(TileRect Rect, int Plane)> areas)
    {
        if (areas.Count < SavedReadings) return false;
        int margin = TileCollisionBaker.FootprintMargin(catalogs);
        try
        {
            return SavesReadings(areas, margin, doc.Regions.Count) &&
                new TileCollisionUnion(map, doc, catalogs).Rebake(areas, margin);
        }
        catch (Exception edge) when (edge is ArgumentOutOfRangeException or InvalidOperationException)
        {
            // Coordinates that do not fit are refused by the area that meets them, after the areas before it.
            return false;
        }
    }

    static bool SavesReadings(IReadOnlyList<(TileRect Rect, int Plane)> areas, int margin, int loaded)
    {
        long missing = (long)SavedReadings * loaded;
        foreach (var (rect, _) in areas)
        {
            if (rect.IsEmpty) continue;
            missing -= Math.Min(loaded, Window.Of(rect.Expand(1).Expand(margin)).Count);
            if (missing <= 0) return true;
        }
        return false;
    }

    bool Rebake(IReadOnlyList<(TileRect Rect, int Plane)> areas, int margin)
    {
        foreach (var (rect, plane) in areas)
            if (!rect.IsEmpty && !Join(rect.Expand(1), plane)) return false;
        var near = Window.Of(_box.Expand(margin));
        foreach (var ((coord, plane), rows) in _dirty)
            if (doc.GetRegion(coord) is { } region) map.WriteGround(region, plane, 0, rows);
        foreach (TileRegion region in doc.LoadedRegions)
            if (near.Contains(region.Coord) && !ApplyObjects(region)) return false;
        return true;
    }

    bool Join(TileRect clear, int plane)
    {
        if ((uint)plane >= (uint)Math.Min(map.PlaneCount, doc.PlaneCount)) return false;
        _box = _box.Union(clear);
        var window = Window.Of(clear);
        for (int rz = window.First.Rz; rz <= window.Last.Rz; rz++)
            for (int rx = window.First.Rx; rx <= window.Last.Rx; rx++)
            {
                var coord = new RegionCoord(rx, rz);
                if (!_dirty.TryGetValue((coord, plane), out ulong[]? rows))
                {
                    TileRegion? region = doc.GetRegion(coord);
                    // An object writes only into storage that its area finds, so a region that comes or goes needs the order of the areas.
                    if (map.HasRegion(coord) != (region is not null) || plane >= region?.Planes.Length) return false;
                    _dirty.Add((coord, plane), rows = new ulong[TileRegion.Size]);
                }
                var tiles = TileRowMask.Of(coord, clear);
                for (int z = tiles.Z; z < tiles.FarZ; z++) rows[z] |= tiles.Columns;
            }
        return true;
    }

    bool ApplyObjects(TileRegion region)
    {
        foreach (TileObject o in region.Objects)
        {
            if (catalogs.Archetype(o.ArchetypeId) is not { } archetype) continue;
            TileRect footprint = TileFootprint.Of(archetype, o.X, o.Z, o.Rotation);
            // An area looks for objects by the region of their anchor, so it can miss one that stands outside of its region.
            if (footprint.IsEmpty || RegionCoord.Of(o.X, o.Z) != region.Coord) return false;
            if (TouchesDirty(footprint.Expand(1), o.Plane)) TileCollisionBaker.ApplyObject(map, archetype, o);
        }
        return true;
    }

    bool TouchesDirty(TileRect reach, int plane)
    {
        reach = reach.Intersect(_box);
        if (reach.IsEmpty) return false;
        var window = Window.Of(reach);
        // An object can span more regions than the areas dirtied, so the shorter of the two walks answers.
        if (window.Count > _dirty.Count)
        {
            foreach (var ((coord, dirtyPlane), rows) in _dirty)
                if (dirtyPlane == plane && window.Contains(coord) && Touches(rows, coord, reach)) return true;
            return false;
        }
        for (int rz = window.First.Rz; rz <= window.Last.Rz; rz++)
            for (int rx = window.First.Rx; rx <= window.Last.Rx; rx++)
            {
                var coord = new RegionCoord(rx, rz);
                if (_dirty.TryGetValue((coord, plane), out ulong[]? rows) && Touches(rows, coord, reach)) return true;
            }
        return false;
    }

    static bool Touches(ulong[] rows, RegionCoord coord, TileRect reach)
    {
        var tiles = TileRowMask.Of(coord, reach);
        for (int z = tiles.Z; z < tiles.FarZ; z++)
            if ((rows[z] & tiles.Columns) != 0) return true;
        return false;
    }
}

/// <summary>The tiles of a rect inside one region that it touches: the rows from Z to FarZ, each with the same columns.</summary>
internal readonly record struct TileRowMask(int Z, int FarZ, ulong Columns)
{
    internal static TileRowMask Of(RegionCoord region, TileRect rect)
    {
        const int size = TileRegion.Size;
        long x = (long)rect.X - region.OriginX, z = (long)rect.Z - region.OriginZ;
        int first = (int)Math.Max(0, x), far = (int)Math.Min(size, x + rect.Width);
        return new((int)Math.Max(0, z), (int)Math.Min(size, z + rect.Height),
            ulong.MaxValue >> (size - (far - first)) << first);
    }
}
