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
        var view = TileNativeWorld.Of(doc).AcquireQueries(catalogs);
        try
        {
            var request = TileLiveHeightQueries.RayRequest(plane, origin, direction, limit);
            var result = Query(view, request, scene, KHAOZ_TILES_PICK_SURFACE, default, default, default);
            return result.surface.found != 0 ? TileLiveHeightQueries.Hit(result.surface) : null;
        }
        finally { view.Return(); }
    }

    internal static int Objects(TileWorldDocument document, TileWorldCatalogs catalogs, int plane,
        Vector3 origin, Vector3 direction, float limit, TileObjectRaycast.BoundsSource bounds,
        List<TileObjectHit> hits, Cut cut, IReadOnlySet<string>? cutArchetypes, TileWorldView? view = null,
        HashSet<long>? startsInside = null)
    {
        hits.Clear();
        startsInside?.Clear();
        if (limit <= 0f || direction.LengthSquared() <= 1e-12f) return 0;
        var world = TileNativeWorld.Of(document).AcquireQueries(catalogs);
        var arrays = PickArrays.Take();
        try
        {
            var request = TileLiveHeightQueries.RayRequest(plane, origin, direction, limit);
            var candidates = Candidates(world, request, arrays);
            if (candidates.IsEmpty) return 0;
            arrays.ReadArchetypes(document, catalogs, candidates, cut.Bytes.IsEmpty ? null : cutArchetypes);
            if (!arrays.AskBounds(bounds)) return 0;

            var found = arrays.HitsFor(candidates.Length);
            var result = Query(world, request, new Scene(default, default, cut, default, default),
                KHAOZ_TILES_PICK_OBJECTS, candidates, arrays.Boxes, found);
            foreach (var hit in found[..checked((int)result.object_count)])
            {
                // Asked after the bounds function, which may have loaded or unloaded a region.
                if (document.FindObject(hit.object_id) is not { } item || view?.IsGameplayObject(item) == false) continue;
                hits.Add(new TileObjectHit(item.Id, item.ArchetypeId, hit.distance));
                if (hit.starts_inside != 0) startsInside?.Add(item.Id);
            }
            return hits.Count;
        }
        finally
        {
            arrays.Return();
            world.Return();
        }
    }

    private static ReadOnlySpan<khaoz_tiles_pick_object_slot> Candidates(TileQueryView view, khaoz_tiles_ray_request request,
        PickArrays arrays)
    {
        while (true)
        {
            khaoz_tiles_product_outcome outcome;
            uint count;
            int status;
            fixed (khaoz_tiles_pick_object_slot* into = arrays.Candidates)
                status = khaoz_tiles_pick_object_candidates(view.Pointer, &request, into, (uint)arrays.Candidates.Length, &count, &outcome);
            if (status != (int)KHAOZ_ERROR_INSUFFICIENT_CAPACITY)
            {
                TileLiveHeightQueries.Check(status, in outcome);
                return arrays.Candidates.AsSpan(0, checked((int)count));
            }
            arrays.Candidates = new khaoz_tiles_pick_object_slot[PickArrays.Grown(checked((int)count))];
        }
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
