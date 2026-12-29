using System;
using System.Collections.Generic;

namespace KhaozEngine.TileWorld;

internal sealed class TileCollisionRebake(TileCollisionMap map, TileWorldDocument doc, TileWorldCatalogs catalogs)
{
    internal const int MinimumAreas = 12;
    const int Size = TileRegion.Size;

    readonly record struct RegionPlane(RegionCoord Region, int Plane);
    readonly record struct RegionWindow(RegionCoord First, RegionCoord Last)
    {
        internal long Count => (Last.Rx - First.Rx + 1L) * (Last.Rz - First.Rz + 1L);

        internal static RegionWindow Of(TileRect rect) =>
            new(RegionCoord.Of(rect.X, rect.Z), RegionCoord.Of(rect.X1 - 1, rect.Z1 - 1));
    }

    sealed class DirtyPlane(TileRegion? region)
    {
        int _x = Size, _z = Size, _farX, _farZ;
        internal TileRegion? Region => region;
        internal readonly ulong[] Rows = new ulong[Size];

        internal void Include(RegionCoord coord, TileRect rect)
        {
            (int x, int z, int farX, int farZ) = LocalBounds(coord, rect);
            _x = Math.Min(_x, x);
            _z = Math.Min(_z, z);
            _farX = Math.Max(_farX, farX);
            _farZ = Math.Max(_farZ, farZ);
            ulong row = Columns(x, farX);
            for (; z < farZ; z++) Rows[z] |= row;
        }

        internal RegionWindow GatherWindow(RegionCoord coord, int margin)
        {
            var first = RegionCoord.Of((int)((long)coord.OriginX + _x - margin),
                (int)((long)coord.OriginZ + _z - margin));
            var last = RegionCoord.Of((int)((long)coord.OriginX + _farX + margin - 1),
                (int)((long)coord.OriginZ + _farZ + margin - 1));
            return new(first, last);
        }

        internal bool Intersects(RegionCoord coord, TileRect footprint)
        {
            (int x, int z, int farX, int farZ) = LocalBounds(coord, footprint);
            ulong columns = Columns(x, farX);
            for (; z < farZ; z++)
                if ((Rows[z] & columns) != 0) return true;
            return false;
        }
    }

    readonly Dictionary<RegionPlane, DirtyPlane> _dirty = [];
    readonly HashSet<int> _planes = [];
    readonly List<(TileObject Object, TileObjectArchetype Archetype)> _objects = [];

    internal static bool TryRebake(TileCollisionMap map, TileWorldDocument doc, TileWorldCatalogs catalogs,
        IReadOnlyList<(TileRect Rect, int Plane)> areas)
    {
        if (doc is null || catalogs is null || doc.PlaneCount != map.PlaneCount) return false;
        int margin = TileCollisionBaker.FootprintMargin(catalogs);
        if (margin < Size / 2 && areas.Count < 2L * doc.Regions.Count && !HasConcentratedAreas(areas)) return false;
        return new TileCollisionRebake(map, doc, catalogs).Rebake(areas, margin);
    }

    static bool HasConcentratedAreas(IReadOnlyList<(TileRect Rect, int Plane)> areas)
    {
        // A small sample spread over the edit can reject sparse work before allocating the union.
        Span<RegionPlane> sampled = stackalloc RegionPlane[8];
        for (int i = 0; i < sampled.Length; i++)
        {
            var (rect, plane) = areas[(int)((long)i * areas.Count / sampled.Length)];
            var key = new RegionPlane(RegionCoord.Of(rect.X, rect.Z), plane);
            if (rect.Width > Size || rect.Height > Size || sampled[..i].Contains(key)) return true;
            sampled[i] = key;
        }
        return false;
    }

    bool Rebake(IReadOnlyList<(TileRect Rect, int Plane)> areas, int margin)
    {
        try
        {
            if (!Collect(areas, margin) || !CollectObjects(Gather(margin))) return false;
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
        foreach (var (key, dirty) in _dirty)
            if (dirty.Region is { } region)
                map.RebakeGround(key.Region, key.Plane, region.Plane(key.Plane), dirty.Rows);
        foreach (var (item, archetype) in _objects) TileCollisionBaker.ApplyObject(map, archetype, item);
        return true;
    }

    bool Collect(IReadOnlyList<(TileRect Rect, int Plane)> areas, int margin)
    {
        int count = 0;
        long separateSearches = 0;
        int loaded = doc.Regions.Count;
        for (int i = 0; i < areas.Count; i++)
        {
            var (rect, plane) = areas[i];
            if (rect.IsEmpty) continue;
            if ((uint)plane >= (uint)map.PlaneCount) return false;

            TileRect clear = rect.Expand(1);
            var window = RegionWindow.Of(clear);
            separateSearches += Math.Min(loaded, RegionWindow.Of(clear.Expand(margin)).Count);
            count++;
            _planes.Add(plane);
            for (int rz = window.First.Rz; rz <= window.Last.Rz; rz++)
                for (int rx = window.First.Rx; rx <= window.Last.Rx; rx++)
                {
                    var coord = new RegionCoord(rx, rz);
                    var key = new RegionPlane(coord, plane);
                    if (!_dirty.TryGetValue(key, out DirtyPlane? rows))
                    {
                        var region = doc.GetRegion(coord);
                        // Storage changes affect which out-of-area object writes survive each rebake.
                        if (map.HasRegion(coord) != (region is not null)) return false;
                        if (region is not null && region.Planes.Length != doc.PlaneCount) return false;
                        _dirty.Add(key, rows = new(region));
                    }
                    rows.Include(coord, clear);
                }
        }
        return count >= 2L * _dirty.Count || separateSearches >= 4L * _dirty.Count;
    }

    IEnumerable<TileRegion> Gather(int margin)
    {
        int loaded = doc.Regions.Count;
        long visits = 0;
        foreach (var (key, dirty) in _dirty)
        {
            visits += dirty.GatherWindow(key.Region, margin).Count;
            if (visits >= loaded) return doc.Regions.Values;
        }
        return GatherNearby(margin);
    }

    IEnumerable<TileRegion> GatherNearby(int margin)
    {
        var visited = new HashSet<RegionCoord>();
        foreach (var (key, dirty) in _dirty)
        {
            var window = dirty.GatherWindow(key.Region, margin);
            for (int rz = window.First.Rz; rz <= window.Last.Rz; rz++)
                for (int rx = window.First.Rx; rx <= window.Last.Rx; rx++)
                {
                    var coord = new RegionCoord(rx, rz);
                    if (visited.Add(coord) && doc.GetRegion(coord) is { } region) yield return region;
                }
        }
    }

    bool CollectObjects(IEnumerable<TileRegion> candidates)
    {
        foreach (TileRegion region in candidates)
            foreach (TileObject item in region.Objects)
            {
                if (!_planes.Contains(item.Plane) || catalogs.Archetype(item.ArchetypeId) is not { } archetype) continue;
                TileRect footprint = TileFootprint.Of(archetype, item.X, item.Z, item.Rotation);
                // The ordinary gather margin covers every intersecting footprint anchored in its own region.
                if (footprint.IsEmpty || RegionCoord.Of(item.X, item.Z) != region.Coord) return false;
                if (TouchesDirty(footprint.Expand(1), item.Plane)) _objects.Add((item, archetype));
            }
        return true;
    }

    bool TouchesDirty(TileRect footprint, int plane)
    {
        var window = RegionWindow.Of(footprint);
        if (window.Count > _dirty.Count)
        {
            foreach (var (key, dirty) in _dirty)
                if (key.Plane == plane && key.Region.Rx >= window.First.Rx && key.Region.Rx <= window.Last.Rx &&
                    key.Region.Rz >= window.First.Rz && key.Region.Rz <= window.Last.Rz &&
                    dirty.Intersects(key.Region, footprint)) return true;
            return false;
        }
        for (int rz = window.First.Rz; rz <= window.Last.Rz; rz++)
            for (int rx = window.First.Rx; rx <= window.Last.Rx; rx++)
            {
                var coord = new RegionCoord(rx, rz);
                if (_dirty.TryGetValue(new(coord, plane), out DirtyPlane? dirty) &&
                    dirty.Intersects(coord, footprint)) return true;
            }
        return false;
    }

    static ulong Columns(int x, int farX) => (ulong.MaxValue >> (Size - (farX - x))) << x;

    static (int X, int Z, int FarX, int FarZ) LocalBounds(RegionCoord region, TileRect rect)
    {
        int x = region.OriginX, z = region.OriginZ;
        return (Math.Max(x, rect.X) - x, Math.Max(z, rect.Z) - z,
            (int)(Math.Min((long)x + Size, rect.X1) - x), (int)(Math.Min((long)z + Size, rect.Z1) - z));
    }
}
