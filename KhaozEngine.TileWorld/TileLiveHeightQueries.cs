using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_tiles_corner_mode;
using static KhaozEngine.Native.Interop.khaoz_tiles_height_kind;

namespace KhaozEngine.TileWorld;

internal static unsafe class TileLiveHeightQueries
{
    internal static short CornerHeightCm(TileWorldDocument document, int x, int z, int plane)
    {
        var view = TileNativeWorld.Of(document).AcquireQueries();
        try
        {
            var tile = new khaoz_tiles_tile_coord { x = x, z = z, plane = plane };
            khaoz_tiles_product_outcome outcome;
            short height;
            int status = khaoz_tiles_query_corner_cm(view.Pointer, tile, &height, &outcome);
            Check(status, in outcome);
            return height;
        }
        finally { view.Return(); }
    }

    internal static float HeightAt(TileWorldDocument document, float worldX, float worldZ, int plane)
    {
        var view = TileNativeWorld.Of(document).AcquireQueries();
        try { return HeightAt(view, worldX, worldZ, plane); }
        finally { view.Return(); }
    }

    internal static float HeightAt(TileQueryView view, float worldX, float worldZ, int plane)
    {
        var point = new khaoz_tiles_height_point { world_x = worldX, world_z = worldZ };
        khaoz_tiles_product_outcome outcome;
        float height;
        int status = khaoz_tiles_query_lattice_height(view.Pointer, plane, point, &height, &outcome);
        Check(status, in outcome);
        return height;
    }

    internal static khaoz_tiles_corner_result Corner(TileWorldDocument document, int x, int z, int plane, bool strict)
    {
        var view = TileNativeWorld.Of(document).AcquireQueries();
        try
        {
            var tile = new khaoz_tiles_tile_coord { x = x, z = z, plane = plane };
            khaoz_tiles_product_outcome outcome;
            khaoz_tiles_corner_result result;
            var mode = strict ? KHAOZ_TILES_CORNER_STRICT : KHAOZ_TILES_CORNER_LEGACY;
            int status = khaoz_tiles_query_corner(view.Pointer, tile, (byte)mode, &result, &outcome);
            Check(status, in outcome);
            return result;
        }
        finally { view.Return(); }
    }

    internal static bool StrictCorner(TileWorldDocument document, int x, int z, int plane,
        Span<RegionCoord> inspectedRegions, out int inspectedCount, out TileCornerHeightRead value, out RegionCoord missing)
    {
        var result = Corner(document, x, z, plane, strict: true);
        inspectedCount = result.inspected_count;
        for (int i = 0; i < inspectedCount; i++)
            inspectedRegions[i] = new RegionCoord(result.inspected[i].rx, result.inspected[i].rz);
        var sample = result.strict;
        bool available = result.availability == (byte)khaoz_tiles_corner_availability.KHAOZ_TILES_CORNER_AVAILABLE;
        value = available
            ? new(sample.height_metres, new RegionCoord(sample.owner.rx, sample.owner.rz), sample.source_plane)
            : default;
        missing = available ? RegionCoord.Of(x, z) : new RegionCoord(result.blocking_owner.rx, result.blocking_owner.rz);
        return available;
    }

    internal static khaoz_tiles_height_result Sample(TileQueryView view, khaoz_tiles_height_kind kind,
        float worldX, float worldZ, int plane)
    {
        var point = new khaoz_tiles_height_point { world_x = worldX, world_z = worldZ };
        khaoz_tiles_product_outcome outcome;
        khaoz_tiles_height_result height;
        int status = kind == KHAOZ_TILES_HEIGHT_WALK
            ? khaoz_tiles_query_walk_height(view.Pointer, plane, point, &height, &outcome)
            : khaoz_tiles_query_heights(view.Pointer, plane, &point, 1, &height, (uint)kind, &outcome);
        Check(status, in outcome);
        return height;
    }

    internal static float GroundForBody(TileWorldDocument document, TileWorldCatalogs? catalogs,
        float worldX, float worldZ, int plane)
    {
        var view = TileNativeWorld.Of(document).AcquireQueries(catalogs);
        try
        {
            var drawn = Sample(view, KHAOZ_TILES_HEIGHT_DRAWN, worldX, worldZ, plane);
            float terrain = drawn.found != 0 ? drawn.height_metres : HeightAt(view, worldX, worldZ, plane);
            if (catalogs is null) return terrain;
            var surface = Sample(view, KHAOZ_TILES_HEIGHT_WALK, worldX, worldZ, plane);
            return surface.found != 0 && surface.height_metres > terrain ? surface.height_metres : terrain;
        }
        finally { view.Return(); }
    }

    internal static void ReadLattice(TileWorldDocument document, int plane, ReadOnlySpan<khaoz_tiles_height_point> points,
        Span<khaoz_tiles_height_result> heights)
    {
        if (heights.Length < points.Length) throw new ArgumentException("Too few height answers.", nameof(heights));
        var view = TileNativeWorld.Of(document).AcquireQueries();
        try
        {
            khaoz_tiles_product_outcome outcome;
            fixed (khaoz_tiles_height_point* source = points)
            fixed (khaoz_tiles_height_result* destination = heights)
            {
                int status = khaoz_tiles_query_heights(view.Pointer, plane, source, (uint)points.Length, destination,
                    (uint)KHAOZ_TILES_HEIGHT_LATTICE, &outcome);
                Check(status, in outcome);
            }
        }
        finally { view.Return(); }
    }

    internal static void ReadCorners(TileWorldDocument document, TileRect rectangle, int plane, Span<short> heights)
    {
        var view = TileNativeWorld.Of(document).AcquireQueries();
        try
        {
            var rect = new khaoz_tiles_tile_rect
            {
                x = rectangle.X, z = rectangle.Z, width = rectangle.Width, height = rectangle.Height,
            };
            khaoz_tiles_product_outcome outcome;
            fixed (short* destination = heights)
            {
                int status = khaoz_tiles_query_corners(view.Pointer, plane, &rect, destination,
                    (uint)heights.Length, &outcome);
                Check(status, in outcome);
            }
        }
        finally { view.Return(); }
    }

    internal static short LowestCorner(TileWorldDocument document, khaoz_tiles_corner_range range, out long cornersRead)
    {
        var view = TileNativeWorld.Of(document).AcquireQueries();
        try
        {
            range.byte_size = (uint)sizeof(khaoz_tiles_corner_range);
            range.abi_version = KHAOZ_NATIVE_ABI_VERSION;
            khaoz_tiles_product_outcome outcome;
            short height;
            long read;
            int status = khaoz_tiles_query_lowest_corner(view.Pointer, &range, &height, &read, &outcome);
            Check(status, in outcome);
            cornersRead = read;
            return height;
        }
        finally { view.Return(); }
    }

    internal static short LowestCorner(TileWorldDocument document, int plane, int x0, int z0, int x1, int z1) =>
        LowestCorner(document, new() { plane = plane, x0 = x0, z0 = z0, x1 = x1, z1 = z1 }, out _);

    internal static bool PlaceBox(TileWorldDocument document, khaoz_tiles_corner_range loaded,
        khaoz_tiles_box_request request, out TilePlacedCollisionBox placed)
    {
        var view = TileNativeWorld.Of(document).AcquireQueries();
        try
        {
            request.byte_size = (uint)sizeof(khaoz_tiles_box_request);
            request.abi_version = KHAOZ_NATIVE_ABI_VERSION;
            loaded.byte_size = (uint)sizeof(khaoz_tiles_corner_range);
            loaded.abi_version = KHAOZ_NATIVE_ABI_VERSION;
            khaoz_tiles_product_outcome outcome;
            khaoz_tiles_placed_box result;
            int status = khaoz_tiles_query_supplied_box(view.Pointer, &request, &loaded, &result, &outcome);
            Check(status, in outcome);
            placed = result.found == 0 ? default : new TilePlacedCollisionBox(
                new Vector3(result.centre.x, result.centre.y, result.centre.z),
                new Vector3(result.half_extents.x, result.half_extents.y, result.half_extents.z),
                result.bottom, result.top,
                new Quaternion(result.orientation[0], result.orientation[1], result.orientation[2], result.orientation[3]),
                result.yaw_degrees);
            return result.found != 0;
        }
        finally { view.Return(); }
    }

    internal static TileHit? GroundRay(TileWorldDocument document, int plane, Vector3 origin,
        Vector3 direction, float limit)
    {
        var view = TileNativeWorld.Of(document).AcquireQueries();
        try
        {
            var question = RayRequest(plane, origin, direction, limit);
            khaoz_tiles_product_outcome outcome;
            khaoz_tiles_ray_hit hit;
            int status = khaoz_tiles_query_ground_ray(view.Pointer, &question, &hit, &outcome);
            Check(status, in outcome);
            return hit.found == 0 ? null : Hit(hit);
        }
        finally { view.Return(); }
    }

    internal static khaoz_tiles_ray_request RayRequest(int plane, Vector3 origin, Vector3 direction, float limit) =>
        new()
        {
            byte_size = (uint)sizeof(khaoz_tiles_ray_request), abi_version = KHAOZ_NATIVE_ABI_VERSION,
            plane = plane, max_metres = limit,
            origin = new() { x = origin.X, y = origin.Y, z = origin.Z },
            direction = new() { x = direction.X, y = direction.Y, z = direction.Z },
        };

    internal static TileHit Hit(khaoz_tiles_ray_hit hit) => new(hit.tile.x, hit.tile.z, hit.tile.plane,
        new Vector3(hit.point.x, hit.point.y, hit.point.z), hit.distance_metres);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void Check(int status, in khaoz_tiles_product_outcome outcome)
    {
        if (status != 0 || outcome.kind != 0) TileProductOutcome.ThrowIfFailed(status, outcome, default);
    }
}
