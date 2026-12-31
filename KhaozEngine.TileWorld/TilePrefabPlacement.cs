using System;

namespace KhaozEngine.TileWorld;

internal static class TilePrefabPlacement
{
    internal static (TileRect Touched, int BaseCm, int Planes) Check(TileWorldDocument doc, TilePrefab prefab, int x, int z, int plane)
    {
        var tiles = new TileRect(x, z, prefab.Width, prefab.Height);
        RequireTileRegions(doc, tiles);
        doc.RequirePlane(plane);
        TileRect touched = TouchedRect(prefab, x, z);
        int planes = Math.Min(prefab.PlaneCount, doc.PlaneCount - plane);
        CheckLayers(doc, prefab, tiles, plane, planes);
        int baseCm = doc.CornerHeightCm(x, z, plane);
        int objectCount = CheckObjects(doc, prefab, x, z, planes);
        CheckMarkers(doc, prefab, x, z, plane, planes);
        if (objectCount != 0) doc.ReserveStampedObjectIds(objectCount);
        return (touched, baseCm, planes);
    }

    internal static TileRect TouchedRect(TilePrefab prefab, int x, int z) =>
        TileRect.FromWideCorners((long)x - 1, (long)z - 1, (long)x + prefab.Width, (long)z + prefab.Height);

    private static void RequireTileRegions(TileWorldDocument doc, TileRect tiles)
    {
        long x1 = (long)tiles.X + tiles.Width, z1 = (long)tiles.Z + tiles.Height;
        if (x1 > int.MaxValue || z1 > int.MaxValue) return;
        RegionCoord lo = RegionCoord.Of(tiles.X, tiles.Z), hi = RegionCoord.Of((int)x1 - 1, (int)z1 - 1);
        for (int rz = lo.Rz; rz <= hi.Rz; rz++)
            for (int rx = lo.Rx; rx <= hi.Rx; rx++)
            {
                var coord = new RegionCoord(rx, rz);
                doc.RequireRegion(Math.Max(tiles.X, coord.OriginX), Math.Max(tiles.Z, coord.OriginZ));
            }
    }

    private static void CheckLayers(TileWorldDocument doc, TilePrefab prefab, TileRect tiles, int plane, int planes)
    {
        for (int i = 0; i < planes; i++)
        {
            if (prefab.Planes[i] is not { } source) continue;
            if (source.HeightsRelative is not null)
            {
                var corners = new TileRect(tiles.X, tiles.Z, tiles.Width + 1, tiles.Height + 1);
                foreach (var region in doc.RegionsTouching(corners)) _ = region.Plane(plane + i);
            }
            else if (source.Underlay is not null || source.Overlay is not null || source.OverlayShape is not null
                || source.OverlayRotation is not null || source.Settings is not null)
            {
                foreach (var region in doc.RegionsTouching(tiles)) _ = region.Plane(plane + i);
            }
        }
    }

    private static int CheckObjects(TileWorldDocument doc, TilePrefab prefab, int x, int z, int planes)
    {
        long next = doc.NextObjectId;
        foreach (TilePrefabObject item in prefab.Objects)
        {
            if (item.Plane >= planes) continue;
            ArgumentException.ThrowIfNullOrWhiteSpace(item.ArchetypeId, "archetypeId");
            long wx = (long)x + item.X, wz = (long)z + item.Z;
            if (!FitsTile(wx, wz))
                throw new TileWorldException(TileWorldRefusal.PrefabObjectOutsideBounds,
                    $"prefab '{TileRefusalDetails.Preview(prefab.Name)}': placing '{TileRefusalDetails.Preview(item.ArchetypeId)}' at ({wx}, {wz}) would put its anchor outside the coordinate range.")
                { PrefabName = prefab.Name, ArchetypeId = item.ArchetypeId, Tile = new(item.X, item.Z, item.Plane), Width = prefab.Width, Height = prefab.Height };
            var region = doc.RequireRegion((int)wx, (int)wz);
            doc.RequireFreeObjectId(next, allocated: next < long.MaxValue);
            region.Objects.ThrowIfCalling();
            next = checked(next + 1);
        }
        return (int)(next - doc.NextObjectId);
    }

    private static void CheckMarkers(TileWorldDocument doc, TilePrefab prefab, int x, int z, int plane, int planes)
    {
        foreach (TilePrefabMarker marker in prefab.Markers)
        {
            if (marker.Plane >= planes) continue;
            ArgumentException.ThrowIfNullOrWhiteSpace(marker.Name, "name");
            long wx = (long)x + marker.X, wz = (long)z + marker.Z;
            if (!FitsTile(wx, wz))
                throw new TileWorldException(TileWorldRefusal.PrefabMarkerOutsideBounds,
                    $"prefab '{TileRefusalDetails.Preview(prefab.Name)}': placing '{TileRefusalDetails.Preview(marker.Name)}' at ({wx}, {wz}) would put its anchor outside the coordinate range.")
                { PrefabName = prefab.Name, MarkerName = marker.Name, Tile = new(marker.X, marker.Z, marker.Plane), Width = prefab.Width, Height = prefab.Height };
            var home = doc.RequireMarkerDestination(marker.Name, (int)wx, (int)wz, plane + marker.Plane);
            home.Markers.ThrowIfCalling();
            if (!TileMarkerRows.AnyCalling) continue;
            foreach (var region in doc.LoadedRegions)
                if (region.Markers.IsCalling && region.Markers.Exists(item => item.Name == marker.Name))
                    region.Markers.ThrowIfCalling();
        }
    }

    private static bool FitsTile(long x, long z) =>
        x is >= int.MinValue and <= int.MaxValue && z is >= int.MinValue and <= int.MaxValue;
}
