using System;
using System.Collections.Generic;
using System.IO;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_status_code;
using static KhaozEngine.Native.Interop.khaoz_tiles_mask_mode;

namespace KhaozEngine.TileWorld;

internal static unsafe class TileNativeWater
{
    internal static bool IsWater(in TileVersionHold hold, TileCoord tile)
    {
        ulong lease = hold.ProductLease(out var context);
        byte water;
        khaoz_tiles_product_outcome outcome;
        khaoz_tiles_refusal refusal;
        int status = khaoz_tiles_is_water(lease, &context, new() { x = tile.X, z = tile.Z, plane = tile.Plane },
            &water, &outcome, &refusal);
        TileProductOutcome.ThrowIfFailed(status, outcome, refusal);
        return water != 0;
    }

    internal static TileWaterBody[] Collect(in TileVersionHold hold, RegionCoord region, int plane)
    {
        ulong lease = hold.ProductLease(out var context);
        var query = new WaterQuery { Lease = lease, Context = context, Region = new() { rx = region.Rx, rz = region.Rz }, Plane = plane };
        return Read(query, ProjectBodies);
    }

    internal static IReadOnlyList<TileRect>[] Components(bool[,] mask) =>
        ReadMask(mask, KHAOZ_TILES_MASK_COMPONENTS, ProjectComponents);

    internal static TileRect[] Rectangles(bool[,] mask) =>
        ReadMask(mask, KHAOZ_TILES_MASK_RECTANGLES, static (_, rectangles) => ProjectRectangles(rectangles));

    private struct WaterQuery
    {
        internal ulong Lease;
        internal khaoz_tiles_read_context Context;
        internal khaoz_tiles_region_coord Region;
        internal int Plane;
        internal khaoz_tiles_mask_desc* Mask;
        internal khaoz_tiles_mask_mode Mode;
    }

    private delegate T[] Project<T>(ReadOnlySpan<khaoz_tiles_water_body> bodies,
        ReadOnlySpan<khaoz_tiles_water_rectangle> rectangles);

    private static T[] ReadMask<T>(bool[,] mask, khaoz_tiles_mask_mode mode, Project<T> project)
    {
        int width = mask.GetLength(0), height = mask.GetLength(1);
        if (width == 0 || height == 0) return [];
        var cells = new byte[mask.Length];
        for (int z = 0; z < height; z++)
            for (int x = 0; x < width; x++)
                cells[z * width + x] = mask[x, z] ? (byte)1 : (byte)0;

        fixed (byte* pointer = cells)
        {
            var input = new khaoz_tiles_mask_desc
            {
                byte_size = (uint)sizeof(khaoz_tiles_mask_desc), abi_version = KHAOZ_NATIVE_ABI_VERSION,
                cells = pointer, cell_count = (uint)cells.Length, width = width, height = height,
            };
            return Read(new() { Mask = &input, Mode = mode }, project);
        }
    }

    private static T[] Read<T>(WaterQuery query, Project<T> project)
    {
        Span<khaoz_tiles_water_body> bodies = stackalloc khaoz_tiles_water_body[16];
        Span<khaoz_tiles_water_rectangle> rectangles = stackalloc khaoz_tiles_water_rectangle[32];
        if (!TryRead(query, bodies, rectangles, out var counts))
        {
            bodies = new khaoz_tiles_water_body[counts.bodies_required];
            rectangles = new khaoz_tiles_water_rectangle[counts.rectangles_required];
            if (!TryRead(query, bodies, rectangles, out counts))
                throw new InvalidDataException("The held water result changed size.");
        }
        return project(bodies[..checked((int)counts.bodies_written)], rectangles[..checked((int)counts.rectangles_written)]);
    }

    private static bool TryRead(WaterQuery query, Span<khaoz_tiles_water_body> bodies,
        Span<khaoz_tiles_water_rectangle> rectangles, out khaoz_tiles_water_counts counts)
    {
        khaoz_tiles_product_outcome outcome = default;
        khaoz_tiles_water_counts result;
        khaoz_tiles_refusal refusal;
        int status;
        fixed (khaoz_tiles_water_body* bodyRows = bodies)
        fixed (khaoz_tiles_water_rectangle* rectangleRows = rectangles)
        {
            var buffers = new khaoz_tiles_water_buffers
            {
                bodies = bodyRows, rectangles = rectangleRows, body_capacity = (uint)bodies.Length,
                rectangle_capacity = (uint)rectangles.Length,
            };
            status = query.Mask != null
                ? khaoz_tiles_water_mask_rectangles(query.Mask, (byte)query.Mode, &buffers, &result, &refusal)
                : khaoz_tiles_read_water(query.Lease, &query.Context, query.Region, query.Plane, &buffers, &result, &outcome, &refusal);
        }
        counts = result;
        if (status == (int)KHAOZ_ERROR_INSUFFICIENT_CAPACITY) return false;
        if (status == (int)KHAOZ_ERROR_OUT_OF_MEMORY) throw new OutOfMemoryException();
        TileProductOutcome.ThrowIfFailed(status, outcome, refusal);
        return true;
    }

    private static TileWaterBody[] ProjectBodies(ReadOnlySpan<khaoz_tiles_water_body> bodies,
        ReadOnlySpan<khaoz_tiles_water_rectangle> rectangles)
    {
        if (bodies.IsEmpty) return [];
        var result = new TileWaterBody[bodies.Length];
        for (int i = 0; i < result.Length; i++)
        {
            var body = bodies[i];
            result[i] = new(ProjectRectangles(BodyRectangles(body, rectangles)), body.surface_y_metres);
        }
        return result;
    }

    private static IReadOnlyList<TileRect>[] ProjectComponents(ReadOnlySpan<khaoz_tiles_water_body> bodies,
        ReadOnlySpan<khaoz_tiles_water_rectangle> rectangles)
    {
        if (bodies.IsEmpty) return [];
        var result = new IReadOnlyList<TileRect>[bodies.Length];
        for (int i = 0; i < result.Length; i++)
            result[i] = ProjectRectangles(BodyRectangles(bodies[i], rectangles));
        return result;
    }

    private static ReadOnlySpan<khaoz_tiles_water_rectangle> BodyRectangles(khaoz_tiles_water_body body,
        ReadOnlySpan<khaoz_tiles_water_rectangle> rectangles) =>
        rectangles.Slice(checked((int)body.rectangle_offset), checked((int)body.rectangle_count));

    private static TileRect[] ProjectRectangles(ReadOnlySpan<khaoz_tiles_water_rectangle> rectangles)
    {
        if (rectangles.IsEmpty) return [];
        var result = new TileRect[rectangles.Length];
        for (int i = 0; i < result.Length; i++)
        {
            var rect = rectangles[i];
            result[i] = new(rect.x, rect.z, rect.width, rect.height);
        }
        return result;
    }
}
