using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using Xunit;

namespace KhaozEngine.Tests.Native;

public sealed partial class NativeLoaderTests
{
    [NativeFact]
    public unsafe void ProducersBindingsMatchNativeLayout()
    {
        nint library = NativeLibrary.Load(AssetPath("khaoz_native_abi_layout_fixture"));
        try
        {
            var native = (delegate* unmanaged[Cdecl]<uint, uint>)NativeLibrary.GetExport(library, "khaoz_test_producers_abi_layout");
            uint member = 0;
            CheckNativeLayout<khaoz_producers_model_vertex>(native, ref member,
                [nameof(khaoz_producers_model_vertex.position),
                 nameof(khaoz_producers_model_vertex.normal),
                 nameof(khaoz_producers_model_vertex.color),
                 nameof(khaoz_producers_model_vertex.uv),
                 nameof(khaoz_producers_model_vertex.tangent)]);
            CheckNativeLayout<khaoz_producers_splat_weights>(native, ref member,
                [nameof(khaoz_producers_splat_weights.grass),
                 nameof(khaoz_producers_splat_weights.dirt),
                 nameof(khaoz_producers_splat_weights.rock),
                 nameof(khaoz_producers_splat_weights.sand),
                 nameof(khaoz_producers_splat_weights.snow)]);
            CheckNativeLayout<khaoz_producers_rgb>(native, ref member,
                [nameof(khaoz_producers_rgb.r),
                 nameof(khaoz_producers_rgb.g),
                 nameof(khaoz_producers_rgb.b)]);
            CheckNativeLayout<khaoz_producers_splat_bias>(native, ref member,
                [nameof(khaoz_producers_splat_bias.dirt),
                 nameof(khaoz_producers_splat_bias.rock),
                 nameof(khaoz_producers_splat_bias.sand),
                 nameof(khaoz_producers_splat_bias.snow)]);
            CheckNativeLayout<khaoz_producers_terrain_chunk_desc>(native, ref member,
                [nameof(khaoz_producers_terrain_chunk_desc.byte_size),
                 nameof(khaoz_producers_terrain_chunk_desc.abi_version),
                 nameof(khaoz_producers_terrain_chunk_desc.cell_x),
                 nameof(khaoz_producers_terrain_chunk_desc.cell_z),
                 nameof(khaoz_producers_terrain_chunk_desc.metres_per_cell),
                 nameof(khaoz_producers_terrain_chunk_desc.resolution),
                 nameof(khaoz_producers_terrain_chunk_desc.skirt_depth),
                 nameof(khaoz_producers_terrain_chunk_desc.snow_line),
                 nameof(khaoz_producers_terrain_chunk_desc.ramp),
                 nameof(khaoz_producers_terrain_chunk_desc.biome_bias)]);
            CheckNativeLayout<khaoz_producers_terrain_chunk_buffers>(native, ref member,
                [nameof(khaoz_producers_terrain_chunk_buffers.vertices),
                 nameof(khaoz_producers_terrain_chunk_buffers.packed_vertices),
                 nameof(khaoz_producers_terrain_chunk_buffers.weights),
                 nameof(khaoz_producers_terrain_chunk_buffers.biomes),
                 nameof(khaoz_producers_terrain_chunk_buffers.indices),
                 nameof(khaoz_producers_terrain_chunk_buffers.vertex_capacity),
                 nameof(khaoz_producers_terrain_chunk_buffers.biome_capacity),
                 nameof(khaoz_producers_terrain_chunk_buffers.index_capacity),
                 nameof(khaoz_producers_terrain_chunk_buffers.vertex_stride),
                 nameof(khaoz_producers_terrain_chunk_buffers.weight_stride),
                 nameof(khaoz_producers_terrain_chunk_buffers.reserved0)]);
            CheckNativeLayout<khaoz_producers_terrain_chunk_result>(native, ref member,
                [nameof(khaoz_producers_terrain_chunk_result.vertex_count),
                 nameof(khaoz_producers_terrain_chunk_result.surface_vertex_count),
                 nameof(khaoz_producers_terrain_chunk_result.index_count),
                 nameof(khaoz_producers_terrain_chunk_result.reserved0),
                 nameof(khaoz_producers_terrain_chunk_result.bounds_min),
                 nameof(khaoz_producers_terrain_chunk_result.bounds_max)]);
            CheckNativeLayout<khaoz_producers_material_slot>(native, ref member,
                [nameof(khaoz_producers_material_slot.material),
                 nameof(khaoz_producers_material_slot.reserved0),
                 nameof(khaoz_producers_material_slot.slot)]);
            CheckNativeLayout<khaoz_producers_ground_range>(native, ref member,
                [nameof(khaoz_producers_ground_range.first),
                 nameof(khaoz_producers_ground_range.count),
                 nameof(khaoz_producers_ground_range.flags)]);
            CheckNativeLayout<khaoz_producers_tile_ground_desc>(native, ref member,
                [nameof(khaoz_producers_tile_ground_desc.byte_size),
                 nameof(khaoz_producers_tile_ground_desc.abi_version),
                 nameof(khaoz_producers_tile_ground_desc.context),
                 nameof(khaoz_producers_tile_ground_desc.rx),
                 nameof(khaoz_producers_tile_ground_desc.rz),
                 nameof(khaoz_producers_tile_ground_desc.plane),
                 nameof(khaoz_producers_tile_ground_desc.flags),
                 nameof(khaoz_producers_tile_ground_desc.jitter_amplitude),
                 nameof(khaoz_producers_tile_ground_desc.feather_width_metres),
                 nameof(khaoz_producers_tile_ground_desc.slots),
                 nameof(khaoz_producers_tile_ground_desc.slot_count),
                 nameof(khaoz_producers_tile_ground_desc.reserved0)]);
            CheckNativeLayout<khaoz_producers_tile_ground_buffers>(native, ref member,
                [nameof(khaoz_producers_tile_ground_buffers.vertices),
                 nameof(khaoz_producers_tile_ground_buffers.merged_vertices),
                 nameof(khaoz_producers_tile_ground_buffers.outline_normals),
                 nameof(khaoz_producers_tile_ground_buffers.indices),
                 nameof(khaoz_producers_tile_ground_buffers.ranges),
                 nameof(khaoz_producers_tile_ground_buffers.vertex_capacity),
                 nameof(khaoz_producers_tile_ground_buffers.range_capacity),
                 nameof(khaoz_producers_tile_ground_buffers.vertex_stride),
                 nameof(khaoz_producers_tile_ground_buffers.range_stride)]);
            CheckNativeLayout<khaoz_producers_tile_ground_result>(native, ref member,
                [nameof(khaoz_producers_tile_ground_result.vertex_count),
                 nameof(khaoz_producers_tile_ground_result.merged_count),
                 nameof(khaoz_producers_tile_ground_result.range_count),
                 nameof(khaoz_producers_tile_ground_result.reserved0)]);
            CheckNativeLayout<khaoz_producers_text_range>(native, ref member,
                [nameof(khaoz_producers_text_range.offset),
                 nameof(khaoz_producers_text_range.count)]);
            CheckNativeLayout<khaoz_producers_interiors_state>(native, ref member,
                [nameof(khaoz_producers_interiors_state.generation),
                 nameof(khaoz_producers_interiors_state.flags),
                 nameof(khaoz_producers_interiors_state.reserved0)]);
            CheckNativeLayout<khaoz_producers_interior_meshes_buffers>(native, ref member,
                [nameof(khaoz_producers_interior_meshes_buffers.names),
                 nameof(khaoz_producers_interior_meshes_buffers.text),
                 nameof(khaoz_producers_interior_meshes_buffers.name_capacity),
                 nameof(khaoz_producers_interior_meshes_buffers.text_capacity)]);
            CheckNativeLayout<khaoz_producers_interior_meshes_result>(native, ref member,
                [nameof(khaoz_producers_interior_meshes_result.name_count),
                 nameof(khaoz_producers_interior_meshes_result.text_count)]);
            CheckNativeLayout<khaoz_producers_interior_mesh>(native, ref member,
                [nameof(khaoz_producers_interior_mesh.first_position),
                 nameof(khaoz_producers_interior_mesh.position_count),
                 nameof(khaoz_producers_interior_mesh.first_index),
                 nameof(khaoz_producers_interior_mesh.index_count)]);
            CheckNativeLayout<khaoz_producers_tile_interiors_desc>(native, ref member,
                [nameof(khaoz_producers_tile_interiors_desc.byte_size),
                 nameof(khaoz_producers_tile_interiors_desc.abi_version),
                 nameof(khaoz_producers_tile_interiors_desc.context),
                 nameof(khaoz_producers_tile_interiors_desc.window_min_x),
                 nameof(khaoz_producers_tile_interiors_desc.window_min_z),
                 nameof(khaoz_producers_tile_interiors_desc.cell_metres),
                 nameof(khaoz_producers_tile_interiors_desc.cells),
                 nameof(khaoz_producers_tile_interiors_desc.fused_transforms),
                 nameof(khaoz_producers_tile_interiors_desc.mesh_count),
                 nameof(khaoz_producers_tile_interiors_desc.meshes),
                 nameof(khaoz_producers_tile_interiors_desc.positions),
                 nameof(khaoz_producers_tile_interiors_desc.indices),
                 nameof(khaoz_producers_tile_interiors_desc.position_count),
                 nameof(khaoz_producers_tile_interiors_desc.index_count)]);
            CheckNativeLayout<khaoz_producers_interior_issue>(native, ref member,
                [nameof(khaoz_producers_interior_issue.kind),
                 nameof(khaoz_producers_interior_issue.reason),
                 nameof(khaoz_producers_interior_issue.object_id),
                 nameof(khaoz_producers_interior_issue.x),
                 nameof(khaoz_producers_interior_issue.z),
                 nameof(khaoz_producers_interior_issue.plane),
                 nameof(khaoz_producers_interior_issue.width),
                 nameof(khaoz_producers_interior_issue.height),
                 nameof(khaoz_producers_interior_issue.top_plane),
                 nameof(khaoz_producers_interior_issue.archetype),
                 nameof(khaoz_producers_interior_issue.mesh),
                 nameof(khaoz_producers_interior_issue.lowest),
                 nameof(khaoz_producers_interior_issue.highest),
                 nameof(khaoz_producers_interior_issue.reserved0)]);
            CheckNativeLayout<khaoz_producers_tile_interiors_buffers>(native, ref member,
                [nameof(khaoz_producers_tile_interiors_buffers.texels),
                 nameof(khaoz_producers_tile_interiors_buffers.issues),
                 nameof(khaoz_producers_tile_interiors_buffers.text),
                 nameof(khaoz_producers_tile_interiors_buffers.texel_capacity),
                 nameof(khaoz_producers_tile_interiors_buffers.issue_capacity),
                 nameof(khaoz_producers_tile_interiors_buffers.text_capacity),
                 nameof(khaoz_producers_tile_interiors_buffers.issue_stride)]);
            CheckNativeLayout<khaoz_producers_tile_interiors_result>(native, ref member,
                [nameof(khaoz_producers_tile_interiors_result.base_y),
                 nameof(khaoz_producers_tile_interiors_result.step_y),
                 nameof(khaoz_producers_tile_interiors_result.merged_cells),
                 nameof(khaoz_producers_tile_interiors_result.out_of_range_cells),
                 nameof(khaoz_producers_tile_interiors_result.issue_count),
                 nameof(khaoz_producers_tile_interiors_result.text_count)]);
            Assert.Equal(uint.MaxValue, native(member));
        }
        finally
        {
            NativeLibrary.Free(library);
        }
    }
}
