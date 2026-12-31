using System;

namespace KhaozEngine.TileWorld;

/// <summary>Detached terrain and material values for CPU region builds.</summary>
internal static class TileWorldBuildSnapshot
{
    internal static TileWorldDocument CaptureGround(TileWorldDocument document, RegionCoord region,
        bool captureOpticalProvenance = false, Action<int, int>? manifestRead = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        var snapshot = new TileWorldDocument
        {
            Id = document.Id,
            DisplayName = document.DisplayName,
            TileSize = document.TileSize,
            PlaneCount = document.PlaneCount,
            PlaneHeight = document.PlaneHeight,
        };
        int lookups = 0, copied = 0;
        for (int rz = region.Rz - 1; rz <= region.Rz + 1; rz++)
            for (int rx = region.Rx - 1; rx <= region.Rx + 1; rx++)
            {
                var coord = new RegionCoord(rx, rz);
                if (document.GetRegion(coord) is not { } source)
                {
                    // Closed corner reads can step west or south by one tile, and the topology halo stays inside this ring.
                    if (captureOpticalProvenance)
                    {
                        lookups++;
                        if (document.UnloadedRegionHashes.TryGetValue(coord, out string? hash))
                        {
                            snapshot.UnloadedRegionHashes.Add(coord, hash);
                            copied++;
                        }
                    }
                    continue;
                }
                TileRegion copy = snapshot.GetOrCreateRegion(coord);
                for (int plane = 0; plane < document.PlaneCount; plane++)
                    copy.Planes[plane] = source.Planes[plane].Copy();
                copy.Dirty = false;
            }
        manifestRead?.Invoke(lookups, copied);
        return snapshot;
    }

    internal static TileWorldCatalogs CaptureMaterials(TileWorldCatalogs catalogs)
    {
        ArgumentNullException.ThrowIfNull(catalogs);
        return catalogs.CopyMaterials();
    }
}
