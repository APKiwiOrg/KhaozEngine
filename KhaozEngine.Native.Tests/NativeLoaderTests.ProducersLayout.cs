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
            Assert.Equal(uint.MaxValue, native(member));
        }
        finally
        {
            NativeLibrary.Free(library);
        }
    }
}
