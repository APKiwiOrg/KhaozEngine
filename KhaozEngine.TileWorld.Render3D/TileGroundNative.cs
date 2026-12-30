using System;
using System.Numerics;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.TileWorld;

/// <summary>One native ground mesh: nothing to upload when no tile is drawn, and one range per tile or coarse
/// cell either way.</summary>
internal readonly record struct TileGroundNativeMesh(PreparedTileGround? Ground,
    khaoz_producers_ground_range[] Ranges)
{
    /// <summary>The answer for a region that is not there.</summary>
    internal static TileGroundNativeMesh Nothing(TileGroundLod lod) =>
        new(null, new khaoz_producers_ground_range[TileGroundNative.RangeCount(lod)]);
}

/// <summary>Meshes one region-plane's ground in one native call over one leased version.</summary>
internal static unsafe class TileGroundNative
{
    internal static void RequireLod(TileGroundLod lod)
    {
        if (lod is not TileGroundLod.Full and not TileGroundLod.Coarse4)
            throw new ArgumentOutOfRangeException(nameof(lod));
    }

    internal static int RangeCount(TileGroundLod lod) => lod == TileGroundLod.Full
        ? TileRegion.TileCount
        : TileRegion.TileCount / (TileGroundMesher.CoarsestCellSize * TileGroundMesher.CoarsestCellSize);

    /// <summary>Meshes the document as it stands, on the thread that owns it.</summary>
    internal static TileGroundNativeMesh BuildHere(TileWorldDocument document, TileWorldCatalogs catalogs,
        RegionCoord region, int plane, TileGroundLod lod, TileGroundMesherOptions options)
    {
        RequireLod(lod);
        document.RequirePlane(plane);
        if (document.GetRegion(region) is null) return TileGroundNativeMesh.Nothing(lod);
        ushort[] materials = TileGroundSlotTable.MaterialsOf(document, region, plane);
        using TileRendererLease lease = TileGroundLease.Take(document, catalogs);
        return Build(lease, region, plane, lod, options, TileGroundSlotTable.Map(materials, options.Slots));
    }

    internal static TileGroundNativeMesh Build(TileRendererLease lease, RegionCoord region, int plane,
        TileGroundLod lod, TileGroundMesherOptions options, khaoz_producers_material_slot[] slots)
    {
        var desc = new khaoz_producers_tile_ground_desc
        {
            byte_size = (uint)sizeof(khaoz_producers_tile_ground_desc),
            abi_version = KHAOZ_NATIVE_ABI_VERSION,
            context = TileNativeWriter.ContextOf(new khaoz_tiles_publication_info
            {
                lineage = lease.Lineage,
                binding = lease.Binding,
            }),
            rx = region.Rx,
            rz = region.Rz,
            plane = plane,
            flags = (lod == TileGroundLod.Coarse4 ? KHAOZ_PRODUCERS_TILE_GROUND_COARSE : 0u)
                | (options.SmoothNormals ? KHAOZ_PRODUCERS_TILE_GROUND_SMOOTH_NORMALS : 0u),
            jitter_amplitude = options.JitterAmplitude,
            feather_width_metres = options.OverlayFeatherWidthMetres,
            slot_count = (uint)slots.Length,
        };
        khaoz_producers_tile_ground_result result = default;
        fixed (khaoz_producers_material_slot* slotPointer = slots)
        {
            desc.slots = slotPointer;
            Check(khaoz_producers_tile_ground(lease.Token, &desc, &result));
        }
        using var owner = new NativeProducerResult(result.token);
        GC.KeepAlive(lease);
        return new TileGroundNativeMesh(Ground(owner, result), owner.Rows(result.ranges, result.range_count).ToArray());
    }

    static PreparedTileGround? Ground(NativeProducerResult owner, in khaoz_producers_tile_ground_result result)
    {
        if (result.vertex_count == 0) return null;
        ModelVertex[] vertices = owner.Rows((ModelVertex*)result.vertices, result.vertex_count).ToArray();
        var order = new uint[vertices.Length];
        for (int i = 0; i < order.Length; i++) order[i] = (uint)i;
        var mesh = new GltfMesh(vertices, order);
        Vector3[] outlines = owner.Rows((Vector3*)result.outline_normals, result.merged_count).ToArray();
        // Without a repeat the upload copies the mesh's own arrays, as the merge on the scene thread did.
        var streams = result.merged_count == result.vertex_count
            ? new GroundUploadStreams(vertices, outlines, order)
            : new GroundUploadStreams(owner.Rows((ModelVertex*)result.merged_vertices, result.merged_count).ToArray(),
                outlines, owner.Rows(result.indices, result.vertex_count).ToArray());
        return new PreparedTileGround(mesh, new PreparedGroundUpload(mesh, streams));
    }

    static void Check(int status)
    {
        if (status == (int)khaoz_status_code.KHAOZ_OK) return;
        if (status == (int)khaoz_status_code.KHAOZ_ERROR_OUT_OF_MEMORY) throw new OutOfMemoryException();
        throw new InvalidOperationException(NativeGpuApi.Message($"The native ground mesher refused with status {status}"));
    }
}
