using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D.Internal;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.TileWorld;

/// <summary>Which interiors one published version has. A managed only world has none here.</summary>
internal readonly record struct TileInteriorState(ulong Lineage, ulong Binding, ulong Generation, bool ManagedOnly);

/// <summary>The native interior calls. The caller owns each result.</summary>
internal static unsafe class TileInteriorNative
{
    internal static TileInteriorState State(TileRendererLease lease)
    {
        khaoz_tiles_read_context context = ContextOf(lease);
        khaoz_producers_interiors_state state = default;
        Check(khaoz_producers_tile_interiors_generation(lease.Token, &context, &state));
        GC.KeepAlive(lease);
        return new TileInteriorState(lease.Lineage, lease.Binding, state.generation,
            (state.flags & KHAOZ_PRODUCERS_INTERIORS_MANAGED_ONLY) != 0);
    }

    /// <summary>Builds the interiors of the leased version, which the token keeps for every field.</summary>
    internal static khaoz_producers_interior_meshes_result Collect(TileRendererLease lease)
    {
        khaoz_tiles_read_context context = ContextOf(lease);
        khaoz_producers_interior_meshes_result result = default;
        Check(khaoz_producers_tile_interiors_meshes(lease.Token, &context, &result));
        GC.KeepAlive(lease);
        return result;
    }

    /// <summary>The mesh keys that the roofs name, each once. A roof without a key names the empty text.</summary>
    internal static string[] MeshNames(NativeProducerResult interiors, in khaoz_producers_interior_meshes_result result)
    {
        ReadOnlySpan<khaoz_producers_text_range> ranges = interiors.Rows(result.names, result.name_count);
        ReadOnlySpan<char> text = interiors.Rows((char*)result.text, result.text_count);
        var names = new string[ranges.Length];
        for (int i = 0; i < names.Length; i++)
            names[i] = new string(text.Slice((int)ranges[i].offset, (int)ranges[i].count));
        return names;
    }

    /// <summary>Makes the field from the meshes of <see cref="MeshNames"/>, null for an unreadable one.</summary>
    internal static khaoz_producers_tile_interiors_result Build(NativeProducerResult interiors, InteriorWindow window,
        IReadOnlyList<ClearanceMesh?> meshes)
    {
        var rows = new khaoz_producers_interior_mesh[meshes.Count];
        int positionCount = 0, indexCount = 0;
        for (int i = 0; i < rows.Length; i++)
        {
            if (meshes[i] is not { } mesh) continue;
            rows[i] = new khaoz_producers_interior_mesh
            {
                first_position = (uint)positionCount,
                position_count = (uint)mesh.Positions.Count,
                first_index = (uint)indexCount,
                index_count = (uint)mesh.Indices.Count,
            };
            positionCount = checked(positionCount + mesh.Positions.Count);
            indexCount = checked(indexCount + mesh.Indices.Count);
        }
        var positions = new Vector3[positionCount];
        var indices = new int[indexCount];
        for (int i = 0; i < rows.Length; i++)
        {
            if (meshes[i] is not { } mesh) continue;
            for (int p = 0; p < mesh.Positions.Count; p++) positions[rows[i].first_position + p] = mesh.Positions[p];
            for (int n = 0; n < mesh.Indices.Count; n++) indices[rows[i].first_index + n] = mesh.Indices[n];
        }

        var desc = new khaoz_producers_tile_interiors_desc
        {
            byte_size = (uint)sizeof(khaoz_producers_tile_interiors_desc),
            abi_version = KHAOZ_NATIVE_ABI_VERSION,
            window_min_x = window.Min.X,
            window_min_z = window.Min.Y,
            cell_metres = window.CellSize,
            cells = window.Cells,
            fused_transforms = NativeFrameMath.FusedTransforms,
            mesh_count = (uint)rows.Length,
            position_count = (uint)positionCount,
            index_count = (uint)indexCount,
        };
        khaoz_producers_tile_interiors_result result = default;
        fixed (khaoz_producers_interior_mesh* meshPointer = rows)
        fixed (Vector3* positionPointer = positions)
        fixed (int* indexPointer = indices)
        {
            desc.meshes = meshPointer;
            desc.positions = (float*)positionPointer;
            desc.indices = indexPointer;
            Check(khaoz_producers_tile_interiors(interiors.Token, &desc, &result));
        }
        return result;
    }

    static khaoz_tiles_read_context ContextOf(TileRendererLease lease) => TileNativeWriter.ContextOf(
        new khaoz_tiles_publication_info { lineage = lease.Lineage, binding = lease.Binding });

    static void Check(int status)
    {
        if (status == (int)khaoz_status_code.KHAOZ_OK) return;
        if (status == (int)khaoz_status_code.KHAOZ_ERROR_OUT_OF_MEMORY) throw new OutOfMemoryException();
        throw new InvalidOperationException(
            NativeGpuApi.Message($"The native interior collection refused with status {status}"));
    }
}
