using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_status_code;

namespace KhaozEngine.TileWorld;

internal static unsafe class TileLiveWalkRay
{
    internal static TileHit? Pick(TileWorldDocument document, TileWorldCatalogs catalogs, int plane, Vector3 origin,
        Vector3 direction, float limit, Func<TileObject, bool>? include, Func<TileObject, Vector3, bool>? acceptPoint)
    {
        var request = TileLiveHeightQueries.RayRequest(plane, origin, direction, limit);
        return include is null && acceptPoint is null
            ? PickNearest(document, catalogs, request)
            : PickFiltered(document, catalogs, request, include, acceptPoint);
    }

    private static TileHit? PickNearest(TileWorldDocument document, TileWorldCatalogs catalogs, khaoz_tiles_ray_request request)
    {
        var view = TileNativeWorld.Of(document).AcquireQueries(catalogs);
        try
        {
            khaoz_tiles_ray_hit hit;
            khaoz_tiles_product_outcome outcome;
            int status = khaoz_tiles_query_walk_ray(view.Pointer, &request, &hit, &outcome);
            TileLiveHeightQueries.Check(status, in outcome);
            return hit.found == 0 ? null : TileLiveHeightQueries.Hit(hit);
        }
        finally { view.Return(); }
    }

    private static TileHit? PickFiltered(TileWorldDocument document, TileWorldCatalogs catalogs,
        khaoz_tiles_ray_request request, Func<TileObject, bool>? include, Func<TileObject, Vector3, bool>? acceptPoint)
    {
        // Kept by the object and not by its id, which two objects can share after an edit.
        Dictionary<TileObject, bool>? included = include is null ? null : new();
        HashSet<(TileObject, uint)>? rejected = acceptPoint is null ? null : new();
        Span<khaoz_tiles_walk_candidate> candidates = stackalloc khaoz_tiles_walk_candidate[12];
        var world = TileNativeWorld.Of(document);
        while (true)
        {
            var stamp = (document.Now, TileCatalogWrites.Count);
            int count;
            var view = world.AcquireQueries(catalogs);
            try
            {
                if (!ReadCandidates(view, request, candidates, out count))
                {
                    candidates = new khaoz_tiles_walk_candidate[count];
                    if (!ReadCandidates(view, request, candidates, out count))
                        throw new InvalidOperationException("The held walk ray changed its candidate count.");
                }
            }
            finally { view.Return(); }

            bool refresh = false;
            foreach (var candidate in candidates[..count])
            {
                TileObject item = document.GetRegion(new(candidate.region.rx, candidate.region.rz))!.Objects[(int)candidate.object_slot];
                var surface = (item, candidate.surface_slot);
                if (rejected?.Contains(surface) == true) continue;
                if (included is not null)
                {
                    if (!included.TryGetValue(item, out bool accepted))
                    {
                        included.Add(item, accepted = include!(item));
                        refresh = stamp != (document.Now, TileCatalogWrites.Count);
                        if (refresh) break;
                    }
                    if (!accepted) continue;
                }

                var hit = TileLiveHeightQueries.Hit(candidate.hit);
                if (acceptPoint is null || acceptPoint(item, hit.Point)) return hit;
                rejected!.Add(surface);
                refresh = stamp != (document.Now, TileCatalogWrites.Count);
                if (refresh) break;
            }

            if (!refresh) return null;
        }
    }

    private static bool ReadCandidates(TileQueryView view, khaoz_tiles_ray_request request,
        Span<khaoz_tiles_walk_candidate> candidates, out int count)
    {
        khaoz_tiles_product_outcome outcome;
        uint required;
        fixed (khaoz_tiles_walk_candidate* output = candidates)
        {
            int status = khaoz_tiles_query_walk_hits(view.Pointer, &request, output, (uint)candidates.Length,
                &required, &outcome);
            count = checked((int)required);
            if (status == (int)KHAOZ_ERROR_INSUFFICIENT_CAPACITY) return false;
            TileLiveHeightQueries.Check(status, in outcome);
            return true;
        }
    }
}
