using System;
using System.Buffers;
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
    // Room for a region without a feather: four triangles a tile. A short buffer reports what it needs.
    const int FirstCapacity = TileRegion.TileCount * 12;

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
        ulong token = lease.Token;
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
        var ranges = new khaoz_producers_ground_range[RangeCount(lod)];
        for (int capacity = FirstCapacity; ;)
        {
            var scratch = new Scratch(capacity);
            try
            {
                khaoz_producers_tile_ground_result result = default;
                int status;
                fixed (khaoz_producers_material_slot* slotPointer = slots)
                fixed (khaoz_producers_ground_range* rangePointer = ranges)
                fixed (ModelVertex* vertexPointer = scratch.Vertices)
                fixed (ModelVertex* mergedPointer = scratch.Merged)
                fixed (Vector3* outlinePointer = scratch.Outlines)
                fixed (uint* indexPointer = scratch.Indices)
                {
                    desc.slots = slotPointer;
                    var buffers = new khaoz_producers_tile_ground_buffers
                    {
                        vertices = (khaoz_producers_model_vertex*)vertexPointer,
                        merged_vertices = (khaoz_producers_model_vertex*)mergedPointer,
                        outline_normals = (float*)outlinePointer,
                        indices = indexPointer,
                        ranges = rangePointer,
                        vertex_capacity = (uint)capacity,
                        range_capacity = (uint)ranges.Length,
                        vertex_stride = (uint)sizeof(ModelVertex),
                        range_stride = (uint)sizeof(khaoz_producers_ground_range),
                    };
                    status = khaoz_producers_tile_ground(token, &desc, &buffers, &result);
                }
                if (status == (int)khaoz_status_code.KHAOZ_ERROR_INSUFFICIENT_CAPACITY
                    && result.vertex_count > (uint)capacity)
                {
                    capacity = checked((int)result.vertex_count);
                    continue;
                }
                Check(status);
                GC.KeepAlive(lease);
                return new TileGroundNativeMesh(
                    scratch.Ground((int)result.vertex_count, (int)result.merged_count), ranges);
            }
            finally
            {
                scratch.Return();
            }
        }
    }

    static void Check(int status)
    {
        if (status == (int)khaoz_status_code.KHAOZ_OK) return;
        if (status == (int)khaoz_status_code.KHAOZ_ERROR_OUT_OF_MEMORY) throw new OutOfMemoryException();
        throw new InvalidOperationException(NativeGpuApi.Message($"The native ground mesher refused with status {status}"));
    }

    readonly struct Scratch(int capacity)
    {
        internal ModelVertex[] Vertices { get; } = ArrayPool<ModelVertex>.Shared.Rent(capacity);
        internal ModelVertex[] Merged { get; } = ArrayPool<ModelVertex>.Shared.Rent(capacity);
        internal Vector3[] Outlines { get; } = ArrayPool<Vector3>.Shared.Rent(capacity);
        internal uint[] Indices { get; } = ArrayPool<uint>.Shared.Rent(capacity);

        internal PreparedTileGround? Ground(int count, int merged)
        {
            if (count == 0) return null;
            var vertices = Vertices.AsSpan(0, count).ToArray();
            var order = new uint[count];
            for (int i = 0; i < order.Length; i++) order[i] = (uint)i;
            var mesh = new GltfMesh(vertices, order);
            var outlines = Outlines.AsSpan(0, merged).ToArray();
            // Without a repeat the upload copies the mesh's own arrays, as the merge on the scene thread did.
            var streams = merged == count
                ? new GroundUploadStreams(vertices, outlines, order)
                : new GroundUploadStreams(Merged.AsSpan(0, merged).ToArray(), outlines,
                    Indices.AsSpan(0, count).ToArray());
            return new PreparedTileGround(mesh, new PreparedGroundUpload(mesh, streams));
        }

        internal void Return()
        {
            ArrayPool<ModelVertex>.Shared.Return(Vertices);
            ArrayPool<ModelVertex>.Shared.Return(Merged);
            ArrayPool<Vector3>.Shared.Return(Outlines);
            ArrayPool<uint>.Shared.Return(Indices);
        }
    }
}
