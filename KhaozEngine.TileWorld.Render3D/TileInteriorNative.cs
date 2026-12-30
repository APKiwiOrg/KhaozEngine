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

/// <summary>What one native field call wrote beside its texels.</summary>
internal readonly record struct TileInteriorNativeField(InteriorEncoding Encoding, int MergedCells,
    int OutOfRangeCells, khaoz_producers_interior_issue[] Issues, string Text);

/// <summary>The native interior calls over one leased version.</summary>
internal static unsafe class TileInteriorNative
{
    // A short buffer reports what it needs.
    const int FirstNames = 64, FirstIssues = 64, FirstText = 4096;

    internal static TileInteriorState State(TileRendererLease lease)
    {
        khaoz_tiles_read_context context = ContextOf(lease);
        khaoz_producers_interiors_state state = default;
        Check(khaoz_producers_tile_interiors_generation(lease.Token, &context, &state));
        GC.KeepAlive(lease);
        return new TileInteriorState(lease.Lineage, lease.Binding, state.generation,
            (state.flags & KHAOZ_PRODUCERS_INTERIORS_MANAGED_ONLY) != 0);
    }

    /// <summary>The mesh keys that the roofs name, each once. A roof without a key names the empty text.</summary>
    internal static string[] MeshNames(TileRendererLease lease)
    {
        khaoz_tiles_read_context context = ContextOf(lease);
        var ranges = new khaoz_producers_text_range[FirstNames];
        var text = new char[FirstText];
        khaoz_producers_interior_meshes_result result = default;
        while (true)
        {
            int status;
            fixed (khaoz_producers_text_range* rangePointer = ranges)
            fixed (char* textPointer = text)
            {
                var buffers = new khaoz_producers_interior_meshes_buffers
                {
                    names = rangePointer,
                    text = (ushort*)textPointer,
                    name_capacity = (uint)ranges.Length,
                    text_capacity = (uint)text.Length,
                };
                status = khaoz_producers_tile_interiors_meshes(lease.Token, &context, &buffers, &result);
            }
            if (status == (int)khaoz_status_code.KHAOZ_ERROR_INSUFFICIENT_CAPACITY
                && (result.name_count > (uint)ranges.Length || result.text_count > (uint)text.Length))
            {
                ranges = new khaoz_producers_text_range[result.name_count];
                text = new char[result.text_count];
                continue;
            }
            Check(status);
            GC.KeepAlive(lease);
            var names = new string[result.name_count];
            for (int i = 0; i < names.Length; i++)
                names[i] = new string(text, (int)ranges[i].offset, (int)ranges[i].count);
            return names;
        }
    }

    /// <summary>Fills <paramref name="texels"/> with the field of the window. Meshes are the ones of
    /// <see cref="MeshNames"/> on the same lease, in its order, with null for one that could not be read.</summary>
    internal static TileInteriorNativeField Build(TileRendererLease lease, InteriorWindow window,
        IReadOnlyList<ClearanceMesh?> meshes, byte[] texels)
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
            context = ContextOf(lease),
            window_min_x = window.Min.X,
            window_min_z = window.Min.Y,
            cell_metres = window.CellSize,
            cells = window.Cells,
            fused_transforms = NativeFrameMath.FusedTransforms,
            mesh_count = (uint)rows.Length,
            position_count = (uint)positionCount,
            index_count = (uint)indexCount,
        };
        var issues = new khaoz_producers_interior_issue[FirstIssues];
        var text = new char[FirstText];
        khaoz_producers_tile_interiors_result result = default;
        while (true)
        {
            int status;
            fixed (khaoz_producers_interior_mesh* meshPointer = rows)
            fixed (Vector3* positionPointer = positions)
            fixed (int* indexPointer = indices)
            fixed (byte* texelPointer = texels)
            fixed (khaoz_producers_interior_issue* issuePointer = issues)
            fixed (char* textPointer = text)
            {
                desc.meshes = meshPointer;
                desc.positions = (float*)positionPointer;
                desc.indices = indexPointer;
                var buffers = new khaoz_producers_tile_interiors_buffers
                {
                    texels = texelPointer,
                    issues = issuePointer,
                    text = (ushort*)textPointer,
                    texel_capacity = (uint)texels.Length,
                    issue_capacity = (uint)issues.Length,
                    text_capacity = (uint)text.Length,
                    issue_stride = (uint)sizeof(khaoz_producers_interior_issue),
                };
                status = khaoz_producers_tile_interiors(lease.Token, &desc, &buffers, &result);
            }
            if (status == (int)khaoz_status_code.KHAOZ_ERROR_INSUFFICIENT_CAPACITY
                && (result.issue_count > (uint)issues.Length || result.text_count > (uint)text.Length))
            {
                issues = new khaoz_producers_interior_issue[result.issue_count];
                text = new char[result.text_count];
                continue;
            }
            Check(status);
            GC.KeepAlive(lease);
            return new TileInteriorNativeField(new InteriorEncoding(result.base_y, result.step_y),
                result.merged_cells, result.out_of_range_cells,
                issues.AsSpan(0, (int)result.issue_count).ToArray(), new string(text, 0, (int)result.text_count));
        }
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
