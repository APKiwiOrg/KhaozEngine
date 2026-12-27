using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using Xunit;

namespace KhaozEngine.Tests.Native;

public sealed partial class NativeLoaderTests
{
    [NativeFact]
    public unsafe void AssetsBindingsMatchNativeLayout()
    {
        nint library = NativeLibrary.Load(AssetPath("khaoz_native_abi_layout_fixture"));
        try
        {
            var native = (delegate* unmanaged[Cdecl]<uint, uint>)NativeLibrary.GetExport(library, "khaoz_test_assets_abi_layout");
            uint member = 0;
            CheckNativeLayout<khaoz_assets_texture_desc>(native, ref member,
                [nameof(khaoz_assets_texture_desc.size),
                 nameof(khaoz_assets_texture_desc.version),
                 nameof(khaoz_assets_texture_desc.width),
                 nameof(khaoz_assets_texture_desc.height),
                 nameof(khaoz_assets_texture_desc.format),
                 nameof(khaoz_assets_texture_desc.level_count),
                 nameof(khaoz_assets_texture_desc.pixels),
                 nameof(khaoz_assets_texture_desc.pixel_bytes),
                 nameof(khaoz_assets_texture_desc.caller_key)]);
            CheckNativeLayout<khaoz_assets_material_desc>(native, ref member,
                [nameof(khaoz_assets_material_desc.size),
                 nameof(khaoz_assets_material_desc.version),
                 nameof(khaoz_assets_material_desc.albedo),
                 nameof(khaoz_assets_material_desc.alpha_cutoff),
                 nameof(khaoz_assets_material_desc.emissive_factor),
                 nameof(khaoz_assets_material_desc.normal),
                 nameof(khaoz_assets_material_desc.roughness),
                 nameof(khaoz_assets_material_desc.emissive)]);
            CheckNativeLayout<khaoz_assets_mesh_desc>(native, ref member,
                [nameof(khaoz_assets_mesh_desc.size),
                 nameof(khaoz_assets_mesh_desc.version),
                 nameof(khaoz_assets_mesh_desc.material),
                 nameof(khaoz_assets_mesh_desc.caller_key),
                 nameof(khaoz_assets_mesh_desc.vertex_count),
                 nameof(khaoz_assets_mesh_desc.vertex_stride),
                 nameof(khaoz_assets_mesh_desc.vertices),
                 nameof(khaoz_assets_mesh_desc.vertex_bytes),
                 nameof(khaoz_assets_mesh_desc.outline_stride),
                 nameof(khaoz_assets_mesh_desc.outline_normals),
                 nameof(khaoz_assets_mesh_desc.outline_bytes),
                 nameof(khaoz_assets_mesh_desc.index_count),
                 nameof(khaoz_assets_mesh_desc.indices),
                 nameof(khaoz_assets_mesh_desc.index_bytes),
                 nameof(khaoz_assets_mesh_desc.index_format),
                 nameof(khaoz_assets_mesh_desc.program),
                 nameof(khaoz_assets_mesh_desc.reserved)]);
            CheckNativeLayout<khaoz_assets_skinned_mesh_desc>(native, ref member,
                [nameof(khaoz_assets_skinned_mesh_desc.size),
                 nameof(khaoz_assets_skinned_mesh_desc.version),
                 nameof(khaoz_assets_skinned_mesh_desc.material),
                 nameof(khaoz_assets_skinned_mesh_desc.source),
                 nameof(khaoz_assets_skinned_mesh_desc.caller_key),
                 nameof(khaoz_assets_skinned_mesh_desc.vertices),
                 nameof(khaoz_assets_skinned_mesh_desc.vertex_count),
                 nameof(khaoz_assets_skinned_mesh_desc.vertex_stride),
                 nameof(khaoz_assets_skinned_mesh_desc.vertex_bytes),
                 nameof(khaoz_assets_skinned_mesh_desc.bone_count),
                 nameof(khaoz_assets_skinned_mesh_desc.indices),
                 nameof(khaoz_assets_skinned_mesh_desc.index_count),
                 nameof(khaoz_assets_skinned_mesh_desc.index_bytes),
                 nameof(khaoz_assets_skinned_mesh_desc.index_format),
                 nameof(khaoz_assets_skinned_mesh_desc.bounds),
                 nameof(khaoz_assets_skinned_mesh_desc.reserved)]);
            CheckNativeLayout<khaoz_assets_grade_look_desc>(native, ref member,
                [nameof(khaoz_assets_grade_look_desc.size), nameof(khaoz_assets_grade_look_desc.version),
                 nameof(khaoz_assets_grade_look_desc.caller_key), nameof(khaoz_assets_grade_look_desc.pixels),
                 nameof(khaoz_assets_grade_look_desc.pixel_bytes)]);
            CheckNativeLayout<khaoz_assets_water_optics_desc>(native, ref member,
                [nameof(khaoz_assets_water_optics_desc.size), nameof(khaoz_assets_water_optics_desc.version),
                 nameof(khaoz_assets_water_optics_desc.caller_key), nameof(khaoz_assets_water_optics_desc.pixels),
                 nameof(khaoz_assets_water_optics_desc.pixel_bytes), nameof(khaoz_assets_water_optics_desc.width),
                 nameof(khaoz_assets_water_optics_desc.height), nameof(khaoz_assets_water_optics_desc.mode)]);
            CheckNativeLayout<khaoz_assets_water_bathymetry_desc>(native, ref member,
                [nameof(khaoz_assets_water_bathymetry_desc.size), nameof(khaoz_assets_water_bathymetry_desc.version),
                 nameof(khaoz_assets_water_bathymetry_desc.caller_key), nameof(khaoz_assets_water_bathymetry_desc.pixels),
                 nameof(khaoz_assets_water_bathymetry_desc.pixel_bytes), nameof(khaoz_assets_water_bathymetry_desc.resolution)]);
            CheckNativeLayout<khaoz_assets_water_spectrum_desc>(native, ref member,
                [nameof(khaoz_assets_water_spectrum_desc.size), nameof(khaoz_assets_water_spectrum_desc.version),
                 nameof(khaoz_assets_water_spectrum_desc.caller_key), nameof(khaoz_assets_water_spectrum_desc.pixels),
                 nameof(khaoz_assets_water_spectrum_desc.pixel_bytes), nameof(khaoz_assets_water_spectrum_desc.resolution),
                 nameof(khaoz_assets_water_spectrum_desc.cascade_count),
                 nameof(khaoz_assets_water_spectrum_desc.tile_metres),
                 nameof(khaoz_assets_water_spectrum_desc.slope_variance),
                 nameof(khaoz_assets_water_spectrum_desc.mean_wave_number),
                 nameof(khaoz_assets_water_spectrum_desc.significant_height)]);
            CheckNativeLayout<khaoz_assets_interior_field_desc>(native, ref member,
                [nameof(khaoz_assets_interior_field_desc.size), nameof(khaoz_assets_interior_field_desc.version),
                 nameof(khaoz_assets_interior_field_desc.caller_key), nameof(khaoz_assets_interior_field_desc.pixels),
                 nameof(khaoz_assets_interior_field_desc.pixel_bytes), nameof(khaoz_assets_interior_field_desc.cells)]);
            CheckNativeLayout<khaoz_assets_image>(native, ref member,
                [nameof(khaoz_assets_image.pixels), nameof(khaoz_assets_image.pixel_bytes), nameof(khaoz_assets_image.reserved)]);
            CheckNativeLayout<khaoz_assets_texture_array_desc>(native, ref member,
                [nameof(khaoz_assets_texture_array_desc.size), nameof(khaoz_assets_texture_array_desc.version),
                 nameof(khaoz_assets_texture_array_desc.width), nameof(khaoz_assets_texture_array_desc.height),
                 nameof(khaoz_assets_texture_array_desc.format), nameof(khaoz_assets_texture_array_desc.layer_count),
                 nameof(khaoz_assets_texture_array_desc.level_count), nameof(khaoz_assets_texture_array_desc.supplied_levels),
                 nameof(khaoz_assets_texture_array_desc.images), nameof(khaoz_assets_texture_array_desc.image_count)]);
            CheckNativeLayout<khaoz_assets_ground_material_desc>(native, ref member,
                [nameof(khaoz_assets_ground_material_desc.size), nameof(khaoz_assets_ground_material_desc.version),
                 nameof(khaoz_assets_ground_material_desc.caller_key), nameof(khaoz_assets_ground_material_desc.family),
                 nameof(khaoz_assets_ground_material_desc.reserved), nameof(khaoz_assets_ground_material_desc.albedo),
                 nameof(khaoz_assets_ground_material_desc.surface), nameof(khaoz_assets_ground_material_desc.@params),
                 nameof(khaoz_assets_ground_material_desc.params_bytes), nameof(khaoz_assets_ground_material_desc.sampler_filter),
                 nameof(khaoz_assets_ground_material_desc.max_anisotropy), nameof(khaoz_assets_ground_material_desc.mip_lod_bias)]);
            CheckNativeLayout<khaoz_assets_foliage_patch>(native, ref member,
                [nameof(khaoz_assets_foliage_patch.mesh_key), nameof(khaoz_assets_foliage_patch.first_instance),
                 nameof(khaoz_assets_foliage_patch.instance_count), nameof(khaoz_assets_foliage_patch.bounds_min),
                 nameof(khaoz_assets_foliage_patch.bounds_max), nameof(khaoz_assets_foliage_patch.root_min),
                 nameof(khaoz_assets_foliage_patch.root_max), nameof(khaoz_assets_foliage_patch.max_height),
                 nameof(khaoz_assets_foliage_patch.lean_height), nameof(khaoz_assets_foliage_patch.shiver_height),
                 nameof(khaoz_assets_foliage_patch.wind_scale_height), nameof(khaoz_assets_foliage_patch.flags),
                 nameof(khaoz_assets_foliage_patch.reserved)]);
            CheckNativeLayout<khaoz_assets_foliage_batch_desc>(native, ref member,
                [nameof(khaoz_assets_foliage_batch_desc.size), nameof(khaoz_assets_foliage_batch_desc.version),
                 nameof(khaoz_assets_foliage_batch_desc.caller_key), nameof(khaoz_assets_foliage_batch_desc.instances),
                 nameof(khaoz_assets_foliage_batch_desc.patches), nameof(khaoz_assets_foliage_batch_desc.instance_count),
                 nameof(khaoz_assets_foliage_batch_desc.instance_bytes), nameof(khaoz_assets_foliage_batch_desc.patch_count),
                 nameof(khaoz_assets_foliage_batch_desc.patch_bytes), nameof(khaoz_assets_foliage_batch_desc.flags),
                 nameof(khaoz_assets_foliage_batch_desc.reserved), nameof(khaoz_assets_foliage_batch_desc.anchor)]);
            CheckNativeLayout<khaoz_assets_staged_desc>(native, ref member,
                [nameof(khaoz_assets_staged_desc.size), nameof(khaoz_assets_staged_desc.version),
                 nameof(khaoz_assets_staged_desc.kind), nameof(khaoz_assets_staged_desc.water_domain_bytes),
                 nameof(khaoz_assets_staged_desc.texture), nameof(khaoz_assets_staged_desc.material),
                 nameof(khaoz_assets_staged_desc.mesh), nameof(khaoz_assets_staged_desc.texture_array),
                 nameof(khaoz_assets_staged_desc.ground_material), nameof(khaoz_assets_staged_desc.foliage_batch)]);
            CheckNativeLayout<khaoz_assets_write_desc>(native, ref member,
                [nameof(khaoz_assets_write_desc.size), nameof(khaoz_assets_write_desc.version),
                 nameof(khaoz_assets_write_desc.stream), nameof(khaoz_assets_write_desc.byte_count),
                 nameof(khaoz_assets_write_desc.offset), nameof(khaoz_assets_write_desc.bytes)]);
            CheckNativeLayout<khaoz_assets_publish_desc>(native, ref member,
                [nameof(khaoz_assets_publish_desc.size), nameof(khaoz_assets_publish_desc.version),
                 nameof(khaoz_assets_publish_desc.caller_key), nameof(khaoz_assets_publish_desc.references)]);
            Assert.Equal(uint.MaxValue, native(member));
        }
        finally
        {
            NativeLibrary.Free(library);
        }
    }
}
