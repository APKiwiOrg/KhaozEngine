using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using static KhaozEngine.Native.Interop.khaoz_status_code;
using static KhaozEngine.Native.Interop.khaoz_tiles_pick_kind;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.TileWorld.Render3D;

internal static unsafe class TileNativePicker
{
    internal readonly record struct Cut(ReadOnlyMemory<byte> Bytes, khaoz_tiles_pick_cut Input)
    {
        internal static Cut Of(InteriorHeightField? field, InteriorCutFrame frame)
        {
            if (field is null) return default;
            var (window, height) = frame.Uniforms(field);
            return new(field.Texels, new khaoz_tiles_pick_cut
            {
                cells = (uint)field.Window.Cells, texel_bytes = (uint)field.Texels.Length,
                origin_x = frame.OriginX, origin_y = frame.OriginY, origin_z = frame.OriginZ,
                window_x = window.X, window_z = window.Y, inverse_cell_size = window.Z,
                base_y = height.X, inverse_step_y = height.Y,
            });
        }
    }

    internal readonly ref struct Scene(
        ReadOnlySpan<khaoz_tiles_pick_region> regions, ReadOnlySpan<khaoz_tiles_pick_water> water,
        Cut cut,
        ReadOnlySpan<khaoz_tiles_pick_text_range> archetypes, ReadOnlySpan<ushort> units)
    {
        internal readonly ReadOnlySpan<khaoz_tiles_pick_region> Regions = regions;
        internal readonly ReadOnlySpan<khaoz_tiles_pick_water> Water = water;
        internal readonly Cut Cut = cut;
        internal readonly ReadOnlySpan<khaoz_tiles_pick_text_range> Archetypes = archetypes;
        internal readonly ReadOnlySpan<ushort> Units = units;
    }

    internal static TileHit? Surface(TileWorldDocument doc, TileWorldCatalogs catalogs, int plane,
        Vector3 origin, Vector3 direction, float limit, Scene scene)
    {
        var world = TileNativeWorld.Of(doc).AcquireQueries(catalogs);
        try { return Surface(world, TileLiveHeightQueries.RayRequest(plane, origin, direction, limit), scene); }
        finally { world.Return(); }
    }

    internal static TileHit? Surface(TileQueryView world, khaoz_tiles_ray_request request, Scene scene)
    {
        var result = Query(world, request, scene, KHAOZ_TILES_PICK_SURFACE, default, default, default);
        return result.surface.found != 0 ? TileLiveHeightQueries.Hit(result.surface) : null;
    }

    internal static int Objects(TileWorldDocument document, TileWorldCatalogs catalogs, int plane,
        Vector3 origin, Vector3 direction, float limit, TileObjectRaycast.BoundsSource bounds,
        List<TileObjectHit> hits, Cut cut, IReadOnlySet<string>? cutArchetypes, TileWorldView? view = null)
    {
        hits.Clear();
        if (!CanMeet(direction, limit)) return 0;
        var world = TileNativeWorld.Of(document).AcquireQueries(catalogs);
        var arrays = PickArrays.Take();
        try
        {
            var request = TileLiveHeightQueries.RayRequest(plane, origin, direction, limit);
            Search(world, document, catalogs, request, arrays);
            foreach (ref readonly var hit in Meet(world, request, cut, cutArchetypes, bounds, arrays))
            {
                // Asked after the bounds function, which may have loaded or unloaded a region.
                if (view?.IsGameplayRegion(new(hit.region.rx, hit.region.rz)) == false) continue;
                hits.Add(new TileObjectHit(hit.object_id, arrays.KeyOf(hit.candidate), hit.distance));
            }
            return hits.Count;
        }
        finally
        {
            arrays.Return();
            world.Return();
        }
    }

    internal static bool CanMeet(Vector3 direction, float limit) => !(limit <= 0f) && !(direction.LengthSquared() <= 1e-12f);

    /// <summary>Finds the objects near the ray and reads their archetypes. It runs no function of the game, so the live document still is the version that it searched.</summary>
    internal static void Search(TileQueryView world, TileWorldDocument document, TileWorldCatalogs catalogs,
        khaoz_tiles_ray_request request, PickArrays arrays)
    {
        int room = 0;
        while (true)
        {
            var candidates = arrays.RoomFor(room);
            khaoz_tiles_product_outcome outcome;
            uint count;
            int status;
            fixed (khaoz_tiles_pick_object_slot* into = candidates)
                status = khaoz_tiles_pick_object_candidates(world.Pointer, &request, into, (uint)candidates.Length, &count, &outcome);
            room = checked((int)count);
            if (status == (int)KHAOZ_ERROR_INSUFFICIENT_CAPACITY) continue;
            TileLiveHeightQueries.Check(status, in outcome);
            arrays.Read(room, document, catalogs);
            return;
        }
    }

    /// <summary>Asks the game for the boxes and answers what the ray meets, nearest first.</summary>
    internal static Span<khaoz_tiles_pick_object_hit> Meet(TileQueryView world, khaoz_tiles_ray_request request, Cut cut,
        IReadOnlySet<string>? cutArchetypes, TileObjectRaycast.BoundsSource bounds, PickArrays arrays)
    {
        if (!arrays.AskBounds(cut.Bytes.IsEmpty ? null : cutArchetypes, bounds)) return default;
        var hits = arrays.Hits;
        var result = Query(world, request, new Scene(default, default, cut, default, default),
            KHAOZ_TILES_PICK_OBJECTS, arrays.Candidates, arrays.Boxes, hits);
        return hits[..checked((int)result.object_count)];
    }

    private static khaoz_tiles_pick_result Query(TileQueryView view, khaoz_tiles_ray_request request, Scene scene,
        khaoz_tiles_pick_kind kind, ReadOnlySpan<khaoz_tiles_pick_object_slot> candidates,
        ReadOnlySpan<khaoz_tiles_pick_box> boxes, Span<khaoz_tiles_pick_object_hit> hits)
    {
        fixed (khaoz_tiles_pick_region* regions = scene.Regions)
        fixed (khaoz_tiles_pick_water* water = scene.Water)
        fixed (khaoz_tiles_pick_text_range* archetypes = scene.Archetypes)
        fixed (ushort* units = scene.Units)
        fixed (byte* texels = scene.Cut.Bytes.Span)
        fixed (khaoz_tiles_pick_object_slot* objects = candidates)
        fixed (khaoz_tiles_pick_box* local = boxes)
        fixed (khaoz_tiles_pick_object_hit* into = hits)
        {
            var cut = scene.Cut.Input;
            cut.texels = texels;
            var input = new khaoz_tiles_pick_inputs
            {
                byte_size = (uint)sizeof(khaoz_tiles_pick_inputs), abi_version = KHAOZ_NATIVE_ABI_VERSION,
                regions = regions, region_count = (uint)scene.Regions.Length,
                water = water, water_count = (uint)scene.Water.Length,
                cut = cut.texel_bytes != 0 ? &cut : null,
                cut_archetypes = archetypes, cut_archetype_count = (uint)scene.Archetypes.Length,
                cut_units = units, cut_unit_count = (uint)scene.Units.Length,
            };
            khaoz_tiles_pick_result result;
            khaoz_tiles_product_outcome outcome;
            int status = khaoz_tiles_pick(view.Pointer, &request, (uint)kind, &input, objects, (uint)candidates.Length,
                local, (uint)boxes.Length, into, (uint)hits.Length, &result, &outcome);
            TileLiveHeightQueries.Check(status, in outcome);
            return result;
        }
    }
}
