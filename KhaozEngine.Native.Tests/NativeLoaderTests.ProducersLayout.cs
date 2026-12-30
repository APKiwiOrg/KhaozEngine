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
            Assert.Equal(uint.MaxValue, native(member));
        }
        finally
        {
            NativeLibrary.Free(library);
        }
    }
}
