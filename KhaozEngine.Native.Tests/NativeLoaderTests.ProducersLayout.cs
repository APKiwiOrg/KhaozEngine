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
            CheckNativeLayout<khaoz_producers_foliage_mesh>(native, ref member,
                [nameof(khaoz_producers_foliage_mesh.order),
                 nameof(khaoz_producers_foliage_mesh.index),
                 nameof(khaoz_producers_foliage_mesh.generation),
                 nameof(khaoz_producers_foliage_mesh.bounds_min),
                 nameof(khaoz_producers_foliage_mesh.bounds_max),
                 nameof(khaoz_producers_foliage_mesh.alpha_cutoff),
                 nameof(khaoz_producers_foliage_mesh.state)]);
            CheckNativeLayout<khaoz_producers_foliage_instance>(native, ref member,
                [nameof(khaoz_producers_foliage_instance.transform),
                 nameof(khaoz_producers_foliage_instance.motion),
                 nameof(khaoz_producers_foliage_instance.rank),
                 nameof(khaoz_producers_foliage_instance.mesh),
                 nameof(khaoz_producers_foliage_instance.casts_shadows),
                 nameof(khaoz_producers_foliage_instance.reserved0)]);
            CheckNativeLayout<khaoz_producers_foliage_packed>(native, ref member,
                [nameof(khaoz_producers_foliage_packed.model),
                 nameof(khaoz_producers_foliage_packed.parameters),
                 nameof(khaoz_producers_foliage_packed.motion)]);
            CheckNativeLayout<khaoz_producers_foliage_patch>(native, ref member,
                [nameof(khaoz_producers_foliage_patch.mesh),
                 nameof(khaoz_producers_foliage_patch.first_instance),
                 nameof(khaoz_producers_foliage_patch.instance_count),
                 nameof(khaoz_producers_foliage_patch.flags),
                 nameof(khaoz_producers_foliage_patch.bounds_min),
                 nameof(khaoz_producers_foliage_patch.bounds_max),
                 nameof(khaoz_producers_foliage_patch.root_min),
                 nameof(khaoz_producers_foliage_patch.root_max),
                 nameof(khaoz_producers_foliage_patch.max_height),
                 nameof(khaoz_producers_foliage_patch.lean_height),
                 nameof(khaoz_producers_foliage_patch.shiver_height),
                 nameof(khaoz_producers_foliage_patch.wind_scale_height)]);
            CheckNativeLayout<khaoz_producers_foliage_desc>(native, ref member,
                [nameof(khaoz_producers_foliage_desc.byte_size),
                 nameof(khaoz_producers_foliage_desc.abi_version),
                 nameof(khaoz_producers_foliage_desc.anchor_x),
                 nameof(khaoz_producers_foliage_desc.anchor_z),
                 nameof(khaoz_producers_foliage_desc.patch_size),
                 nameof(khaoz_producers_foliage_desc.instance_count),
                 nameof(khaoz_producers_foliage_desc.instance_stride),
                 nameof(khaoz_producers_foliage_desc.mesh_count),
                 nameof(khaoz_producers_foliage_desc.mesh_stride),
                 nameof(khaoz_producers_foliage_desc.reserved0),
                 nameof(khaoz_producers_foliage_desc.instances),
                 nameof(khaoz_producers_foliage_desc.meshes),
                 nameof(khaoz_producers_foliage_desc.roots)]);
            CheckNativeLayout<khaoz_producers_foliage_buffers>(native, ref member,
                [nameof(khaoz_producers_foliage_buffers.packed),
                 nameof(khaoz_producers_foliage_buffers.input_order),
                 nameof(khaoz_producers_foliage_buffers.patches),
                 nameof(khaoz_producers_foliage_buffers.instance_capacity),
                 nameof(khaoz_producers_foliage_buffers.patch_capacity),
                 nameof(khaoz_producers_foliage_buffers.instance_stride),
                 nameof(khaoz_producers_foliage_buffers.patch_stride)]);
            CheckNativeLayout<khaoz_producers_foliage_result>(native, ref member,
                [nameof(khaoz_producers_foliage_result.instance_count),
                 nameof(khaoz_producers_foliage_result.patch_count)]);
            CheckNativeLayout<khaoz_producers_foliage_refusal>(native, ref member,
                [nameof(khaoz_producers_foliage_refusal.reason),
                 nameof(khaoz_producers_foliage_refusal.instance)]);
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
            CheckNativeLayout<khaoz_producers_cover_plant>(native, ref member,
                [nameof(khaoz_producers_cover_plant.transform),
                 nameof(khaoz_producers_cover_plant.position),
                 nameof(khaoz_producers_cover_plant.rank),
                 nameof(khaoz_producers_cover_plant.model),
                 nameof(khaoz_producers_cover_plant.reserved0)]);
            CheckNativeLayout<khaoz_producers_ground_cover_desc>(native, ref member,
                [nameof(khaoz_producers_ground_cover_desc.byte_size),
                 nameof(khaoz_producers_ground_cover_desc.abi_version),
                 nameof(khaoz_producers_ground_cover_desc.context),
                 nameof(khaoz_producers_ground_cover_desc.rx),
                 nameof(khaoz_producers_ground_cover_desc.rz),
                 nameof(khaoz_producers_ground_cover_desc.flags),
                 nameof(khaoz_producers_ground_cover_desc.reserved0)]);
            CheckNativeLayout<khaoz_producers_ground_cover_buffers>(native, ref member,
                [nameof(khaoz_producers_ground_cover_buffers.plants),
                 nameof(khaoz_producers_ground_cover_buffers.models),
                 nameof(khaoz_producers_ground_cover_buffers.text),
                 nameof(khaoz_producers_ground_cover_buffers.plant_capacity),
                 nameof(khaoz_producers_ground_cover_buffers.model_capacity),
                 nameof(khaoz_producers_ground_cover_buffers.text_capacity),
                 nameof(khaoz_producers_ground_cover_buffers.plant_stride),
                 nameof(khaoz_producers_ground_cover_buffers.model_stride),
                 nameof(khaoz_producers_ground_cover_buffers.reserved0)]);
            CheckNativeLayout<khaoz_producers_ground_cover_result>(native, ref member,
                [nameof(khaoz_producers_ground_cover_result.plant_count),
                 nameof(khaoz_producers_ground_cover_result.model_count),
                 nameof(khaoz_producers_ground_cover_result.text_length),
                 nameof(khaoz_producers_ground_cover_result.reserved0)]);
            CheckNativeLayout<khaoz_producers_prop_placement>(native, ref member,
                [nameof(khaoz_producers_prop_placement.position),
                 nameof(khaoz_producers_prop_placement.scale),
                 nameof(khaoz_producers_prop_placement.yaw),
                 nameof(khaoz_producers_prop_placement.mesh)]);
            CheckNativeLayout<khaoz_producers_prop_mesh>(native, ref member,
                [nameof(khaoz_producers_prop_mesh.vertices),
                 nameof(khaoz_producers_prop_mesh.indices),
                 nameof(khaoz_producers_prop_mesh.vertex_count),
                 nameof(khaoz_producers_prop_mesh.index_count)]);
            CheckNativeLayout<khaoz_producers_prop_cluster_desc>(native, ref member,
                [nameof(khaoz_producers_prop_cluster_desc.byte_size),
                 nameof(khaoz_producers_prop_cluster_desc.abi_version),
                 nameof(khaoz_producers_prop_cluster_desc.placements),
                 nameof(khaoz_producers_prop_cluster_desc.meshes),
                 nameof(khaoz_producers_prop_cluster_desc.placement_count),
                 nameof(khaoz_producers_prop_cluster_desc.mesh_count),
                 nameof(khaoz_producers_prop_cluster_desc.placement_stride),
                 nameof(khaoz_producers_prop_cluster_desc.mesh_stride),
                 nameof(khaoz_producers_prop_cluster_desc.vertex_stride),
                 nameof(khaoz_producers_prop_cluster_desc.cell)]);
            CheckNativeLayout<khaoz_producers_prop_cluster_buffers>(native, ref member,
                [nameof(khaoz_producers_prop_cluster_buffers.vertices),
                 nameof(khaoz_producers_prop_cluster_buffers.outline_normals),
                 nameof(khaoz_producers_prop_cluster_buffers.indices),
                 nameof(khaoz_producers_prop_cluster_buffers.vertex_capacity),
                 nameof(khaoz_producers_prop_cluster_buffers.index_capacity),
                 nameof(khaoz_producers_prop_cluster_buffers.vertex_stride),
                 nameof(khaoz_producers_prop_cluster_buffers.reserved0)]);
            CheckNativeLayout<khaoz_producers_prop_cluster_result>(native, ref member,
                [nameof(khaoz_producers_prop_cluster_result.vertex_count),
                 nameof(khaoz_producers_prop_cluster_result.index_count),
                 nameof(khaoz_producers_prop_cluster_result.index_bytes),
                 nameof(khaoz_producers_prop_cluster_result.flags),
                 nameof(khaoz_producers_prop_cluster_result.dropped_corners),
                 nameof(khaoz_producers_prop_cluster_result.bounds_min),
                 nameof(khaoz_producers_prop_cluster_result.bounds_max)]);
            Assert.Equal(uint.MaxValue, native(member));
        }
        finally
        {
            NativeLibrary.Free(library);
        }
    }
}
