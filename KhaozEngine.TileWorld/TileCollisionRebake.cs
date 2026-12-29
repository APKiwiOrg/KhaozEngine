using System;
using System.Collections.Generic;

namespace KhaozEngine.TileWorld;

internal sealed class TileCollisionRebake(TileCollisionMap map, TileWorldDocument doc, TileWorldCatalogs catalogs)
{
    const int Size = TileRegion.Size;

    readonly record struct RegionPlane(RegionCoord Region, int Plane);
    readonly record struct ObjectWrite(TileObject Object, TileObjectArchetype Archetype, int LastArea);

    sealed class DirtyPlane
    {
        internal readonly ulong[] Rows = new ulong[Size];
        internal readonly int[] LastArea = new int[TileRegion.TileCount];

        internal void Include(RegionCoord region, TileRect rect, int area)
        {
            (int x, int z, int farX, int farZ) = LocalBounds(region, rect);
            int width = farX - x;
            ulong row = (ulong.MaxValue >> (Size - width)) << x;
            for (; z < farZ; z++)
            {
                Rows[z] |= row;
                LastArea.AsSpan(TilePlaneData.Index(x, z), width).Fill(area);
            }
        }
    }

    readonly Dictionary<RegionPlane, DirtyPlane> _dirty = [];
    readonly Dictionary<RegionCoord, TileRegion> _gathered = [];
    readonly HashSet<RegionPlane> _gatheredPlanes = [];
    readonly Dictionary<RegionCoord, int> _addedAt = [];
    readonly HashSet<RegionCoord> _removed = [];
    readonly List<(RegionCoord Coord, bool Add)> _structure = [];
    readonly List<ObjectWrite> _objects = [];

    internal bool TryRebake(IReadOnlyList<(TileRect Rect, int Plane)> areas)
    {
        if (doc is null || catalogs is null || doc.PlaneCount != map.PlaneCount) return false;
        try
        {
            if (!Collect(areas) || !CollectObjects()) return false;
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            // Replay malformed coordinates through the single-area path in request order.
            return false;
        }
        foreach (var (coord, add) in _structure)
            if (add) TileCollisionBaker.AddRebakeRegion(map, doc, coord);
            else map.RemoveRegion(coord);
        foreach (var (key, dirty) in _dirty)
            if (!_addedAt.ContainsKey(key.Region) && doc.GetRegion(key.Region) is { } region)
                map.RebakeGround(key.Region, key.Plane, region.Plane(key.Plane), dirty.Rows);
        var additions = _addedAt.Count == 0 ? null : _addedAt;
        foreach (var (item, archetype, lastArea) in _objects)
            // An object restored outside the dirty union could only write to a region already added by that area.
            TileCollisionBaker.ApplyObject(map, archetype, item, additions, lastArea);
        return true;
    }

    bool Collect(IReadOnlyList<(TileRect Rect, int Plane)> areas)
    {
        int margin = TileCollisionBaker.FootprintMargin(catalogs);
        var pendingAdds = new List<RegionCoord>();
        for (int i = 0; i < areas.Count; i++)
        {
            var (rect, plane) = areas[i];
            if (rect.IsEmpty) continue;
            if ((uint)plane >= (uint)map.PlaneCount) return false;

            TileRect clear = rect.Expand(1);
            RegionCoord lo = RegionCoord.Of(clear.X, clear.Z), hi = RegionCoord.Of(clear.X1 - 1, clear.Z1 - 1);
            for (int rz = lo.Rz; rz <= hi.Rz; rz++)
                for (int rx = lo.Rx; rx <= hi.Rx; rx++)
                {
                    var coord = new RegionCoord(rx, rz);
                    var key = new RegionPlane(coord, plane);
                    if (!_dirty.TryGetValue(key, out DirtyPlane? rows))
                        _dirty.Add(key, rows = new());
                    rows.Include(coord, clear, i + 1);

                    if (doc.GetRegion(coord) is not { } region)
                    {
                        if (map.HasRegion(coord) && _removed.Add(coord)) _structure.Add((coord, false));
                        continue;
                    }
                    if (region.Planes.Length != doc.PlaneCount) return false;
                    if (!map.HasRegion(coord) && _addedAt.TryAdd(coord, i + 1))
                    {
                        _ = coord.Rect.Z1;
                        _ = coord.Rect.X1;
                        pendingAdds.Add(coord);
                    }
                }
            foreach (RegionCoord coord in pendingAdds) _structure.Add((coord, true));
            pendingAdds.Clear();

            foreach (TileRegion region in doc.RegionsTouching(clear.Expand(margin)))
            {
                _gathered.TryAdd(region.Coord, region);
                _gatheredPlanes.Add(new(region.Coord, plane));
            }
        }
        return true;
    }

    bool CollectObjects()
    {
        foreach (TileRegion region in _gathered.Values)
            foreach (TileObject item in region.Objects)
            {
                if (!_gatheredPlanes.Contains(new(region.Coord, item.Plane)) ||
                    catalogs.Archetype(item.ArchetypeId) is not { } archetype) continue;
                TileRect footprint = TileFootprint.Of(archetype, item.X, item.Z, item.Rotation);
                // The ordinary gather margin covers every intersecting footprint anchored in its own region.
                if (footprint.IsEmpty || RegionCoord.Of(item.X, item.Z) != region.Coord) return false;
                int lastArea = LastTouch(footprint.Expand(1), item.Plane);
                if (lastArea != 0) _objects.Add(new(item, archetype, lastArea));
            }
        return true;
    }

    int LastTouch(TileRect footprint, int plane)
    {
        int latest = 0;
        RegionCoord lo = RegionCoord.Of(footprint.X, footprint.Z);
        RegionCoord hi = RegionCoord.Of(footprint.X1 - 1, footprint.Z1 - 1);
        long footprintRegions = (hi.Rx - lo.Rx + 1L) * (hi.Rz - lo.Rz + 1L);
        if (footprintRegions > _dirty.Count)
        {
            foreach (var (key, dirty) in _dirty)
                if (key.Plane == plane && key.Region.Rx >= lo.Rx && key.Region.Rx <= hi.Rx &&
                    key.Region.Rz >= lo.Rz && key.Region.Rz <= hi.Rz)
                    latest = LatestInRegion(dirty, key.Region, footprint, latest);
            return latest;
        }
        for (int rz = lo.Rz; rz <= hi.Rz; rz++)
            for (int rx = lo.Rx; rx <= hi.Rx; rx++)
            {
                var coord = new RegionCoord(rx, rz);
                if (_dirty.TryGetValue(new(coord, plane), out DirtyPlane? dirty))
                    latest = LatestInRegion(dirty, coord, footprint, latest);
            }
        return latest;
    }

    static int LatestInRegion(DirtyPlane dirty, RegionCoord coord, TileRect footprint, int latest)
    {
        (int x, int z, int farX, int farZ) = LocalBounds(coord, footprint);
        for (; z < farZ; z++)
            foreach (int area in dirty.LastArea.AsSpan(TilePlaneData.Index(x, z), farX - x))
                latest = Math.Max(latest, area);
        return latest;
    }

    static (int X, int Z, int FarX, int FarZ) LocalBounds(RegionCoord region, TileRect rect)
    {
        int x = region.OriginX, z = region.OriginZ;
        return (Math.Max(x, rect.X) - x, Math.Max(z, rect.Z) - z,
            (int)(Math.Min((long)x + Size, rect.X1) - x), (int)(Math.Min((long)z + Size, rect.Z1) - z));
    }
}
