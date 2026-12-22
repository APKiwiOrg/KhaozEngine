using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using Xunit;

namespace KhaozEngine.Tests.Native;

public sealed partial class NativeLoaderTests
{
    [NativeFact]
    public unsafe void RenderBindingsMatchNativeLayout()
    {
        nint library = NativeLibrary.Load(AssetPath("khaoz_native_abi_layout_fixture"));
        try
        {
            var native = (delegate* unmanaged[Cdecl]<uint, uint>)NativeLibrary.GetExport(library, "khaoz_test_render_abi_layout");
            uint member = 0;
            CheckNativeLayout<khaoz_render_renderer_desc>(native, ref member,
                [nameof(khaoz_render_renderer_desc.size), nameof(khaoz_render_renderer_desc.version),
                 nameof(khaoz_render_renderer_desc.device), nameof(khaoz_render_renderer_desc.backend),
                 nameof(khaoz_render_renderer_desc.host_color_count), nameof(khaoz_render_renderer_desc.host_color_formats),
                 nameof(khaoz_render_renderer_desc.host_depth_format), nameof(khaoz_render_renderer_desc.host_sample_count)]);
            CheckNativeLayout<khaoz_render_refusal>(native, ref member,
                [nameof(khaoz_render_refusal.reason), nameof(khaoz_render_refusal.descriptor_value),
                 nameof(khaoz_render_refusal.device), nameof(khaoz_render_refusal.renderer),
                 nameof(khaoz_render_refusal.block_index),
                 nameof(khaoz_render_refusal.block_kind),
                 nameof(khaoz_render_refusal.expected),
                 nameof(khaoz_render_refusal.actual),
                 nameof(khaoz_render_refusal.feature),
                 nameof(khaoz_render_refusal.reserved)]);
            CheckNativeLayout<khaoz_render_packet_header>(native, ref member,
                [nameof(khaoz_render_packet_header.version),
                 nameof(khaoz_render_packet_header.header_size),
                 nameof(khaoz_render_packet_header.total_size),
                 nameof(khaoz_render_packet_header.block_count)]);
            CheckNativeLayout<khaoz_render_packet_block>(native, ref member,
                [nameof(khaoz_render_packet_block.kind),
                 nameof(khaoz_render_packet_block.offset),
                 nameof(khaoz_render_packet_block.size),
                 nameof(khaoz_render_packet_block.count),
                 nameof(khaoz_render_packet_block.stride),
                 nameof(khaoz_render_packet_block.revision)]);
            CheckNativeLayout<khaoz_render_frame_view>(native, ref member,
                [nameof(khaoz_render_frame_view.frame_index),
                 nameof(khaoz_render_frame_view.absolute_view_projection),
                 nameof(khaoz_render_frame_view.view),
                 nameof(khaoz_render_frame_view.projection),
                 nameof(khaoz_render_frame_view.view_projection),
                 nameof(khaoz_render_frame_view.render_origin),
                 nameof(khaoz_render_frame_view.jitter_pixels),
                 nameof(khaoz_render_frame_view.jitter_clip),
                 nameof(khaoz_render_frame_view.camera_position),
                 nameof(khaoz_render_frame_view.viewport_x),
                 nameof(khaoz_render_frame_view.viewport_y),
                 nameof(khaoz_render_frame_view.viewport_width),
                 nameof(khaoz_render_frame_view.viewport_height),
                 nameof(khaoz_render_frame_view.internal_width),
                 nameof(khaoz_render_frame_view.internal_height),
                 nameof(khaoz_render_frame_view.display_width),
                 nameof(khaoz_render_frame_view.display_height),
                 nameof(khaoz_render_frame_view.camera_cut),
                 nameof(khaoz_render_frame_view.effect_time_seconds)]);
            CheckNativeLayout<khaoz_render_rigid_instance>(native, ref member,
                [nameof(khaoz_render_rigid_instance.mesh_key),
                 nameof(khaoz_render_rigid_instance.motion_key),
                 nameof(khaoz_render_rigid_instance.anchor_x),
                 nameof(khaoz_render_rigid_instance.anchor_y),
                 nameof(khaoz_render_rigid_instance.anchor_z),
                 nameof(khaoz_render_rigid_instance.transform),
                 nameof(khaoz_render_rigid_instance.tint),
                 nameof(khaoz_render_rigid_instance.emissive),
                 nameof(khaoz_render_rigid_instance.dissolve_edge_color),
                 nameof(khaoz_render_rigid_instance.specular),
                 nameof(khaoz_render_rigid_instance.shininess),
                 nameof(khaoz_render_rigid_instance.dissolve),
                 nameof(khaoz_render_rigid_instance.dissolve_edge_width),
                 nameof(khaoz_render_rigid_instance.dissolve_complement),
                 nameof(khaoz_render_rigid_instance.flags)]);
            CheckNativeLayout<khaoz_render_distortion_sprite>(native, ref member,
                [nameof(khaoz_render_distortion_sprite.position),
                 nameof(khaoz_render_distortion_sprite.size),
                 nameof(khaoz_render_distortion_sprite.shape),
                 nameof(khaoz_render_distortion_sprite.shape_param),
                 nameof(khaoz_render_distortion_sprite.life_norm),
                 nameof(khaoz_render_distortion_sprite.seed),
                 nameof(khaoz_render_distortion_sprite.strength),
                 nameof(khaoz_render_distortion_sprite.rotation),
                 nameof(khaoz_render_distortion_sprite.orientation),
                 nameof(khaoz_render_distortion_sprite.soft_fade_scale)]);
            CheckNativeLayout<khaoz_render_distortion_settings>(native, ref member,
                [nameof(khaoz_render_distortion_settings.inverse_view_projection),
                 nameof(khaoz_render_distortion_settings.camera_right),
                 nameof(khaoz_render_distortion_settings.camera_up),
                 nameof(khaoz_render_distortion_settings.soft_fade),
                 nameof(khaoz_render_distortion_settings.divisor)]);
            CheckNativeLayout<khaoz_render_shadow_blob>(native, ref member,
                [nameof(khaoz_render_shadow_blob.position),
                 nameof(khaoz_render_shadow_blob.ground_y),
                 nameof(khaoz_render_shadow_blob.radius),
                 nameof(khaoz_render_shadow_blob.strength),
                 nameof(khaoz_render_shadow_blob.height_above_ground),
                 nameof(khaoz_render_shadow_blob.reserved)]);
            CheckNativeLayout<khaoz_render_ground_decal>(native, ref member,
                [nameof(khaoz_render_ground_decal.center),
                 nameof(khaoz_render_ground_decal.rotation),
                 nameof(khaoz_render_ground_decal.size),
                 nameof(khaoz_render_ground_decal.fill_color),
                 nameof(khaoz_render_ground_decal.outline_color),
                 nameof(khaoz_render_ground_decal.accent_color),
                 nameof(khaoz_render_ground_decal.shape),
                 nameof(khaoz_render_ground_decal.blend),
                 nameof(khaoz_render_ground_decal.pattern),
                 nameof(khaoz_render_ground_decal.void_fallback),
                 nameof(khaoz_render_ground_decal.edge_thickness),
                 nameof(khaoz_render_ground_decal.fill_fraction),
                 nameof(khaoz_render_ground_decal.flash_add),
                 nameof(khaoz_render_ground_decal.y_tolerance),
                 nameof(khaoz_render_ground_decal.max_step),
                 nameof(khaoz_render_ground_decal.feather_width),
                 nameof(khaoz_render_ground_decal.pattern_speed),
                 nameof(khaoz_render_ground_decal.pattern_scale),
                 nameof(khaoz_render_ground_decal.pattern_param),
                 nameof(khaoz_render_ground_decal.interior_dim),
                 nameof(khaoz_render_ground_decal.rim_glow),
                 nameof(khaoz_render_ground_decal.sweep_glow),
                 nameof(khaoz_render_ground_decal.sparkle),
                 nameof(khaoz_render_ground_decal.runner),
                 nameof(khaoz_render_ground_decal.base_fill),
                 nameof(khaoz_render_ground_decal.edge_erosion),
                 nameof(khaoz_render_ground_decal.void_dim),
                 nameof(khaoz_render_ground_decal.reserved)]);
            CheckNativeLayout<khaoz_render_decal_settings>(native, ref member,
                [nameof(khaoz_render_decal_settings.inverse_view_projection),
                 nameof(khaoz_render_decal_settings.quality),
                 nameof(khaoz_render_decal_settings.fused_transforms)]);
            CheckNativeLayout<khaoz_render_ambient_occlusion>(native, ref member,
                [nameof(khaoz_render_ambient_occlusion.inverse_projection),
                 nameof(khaoz_render_ambient_occlusion.radius),
                 nameof(khaoz_render_ambient_occlusion.strength),
                 nameof(khaoz_render_ambient_occlusion.has_inverse_projection),
                 nameof(khaoz_render_ambient_occlusion.reserved)]);
            CheckNativeLayout<khaoz_render_ambient_occlusion_failure>(native, ref member,
                [nameof(khaoz_render_ambient_occlusion_failure.status),
                 nameof(khaoz_render_ambient_occlusion_failure.reason),
                 nameof(khaoz_render_ambient_occlusion_failure.gpu_reason)]);
            CheckNativeLayout<khaoz_render_transition_settings>(native, ref member,
                [nameof(khaoz_render_transition_settings.active),
                 nameof(khaoz_render_transition_settings.style),
                 nameof(khaoz_render_transition_settings.cover),
                 nameof(khaoz_render_transition_settings.reset_generation),
                 nameof(khaoz_render_transition_settings.color)]);
            CheckNativeLayout<khaoz_render_debug_settings>(native, ref member,
                [nameof(khaoz_render_debug_settings.mode)]);
            CheckNativeLayout<khaoz_render_temporal_settings>(native, ref member,
                [nameof(khaoz_render_temporal_settings.active_at_begin),
                 nameof(khaoz_render_temporal_settings.aa_mode),
                 nameof(khaoz_render_temporal_settings.ssaa_factor),
                 nameof(khaoz_render_temporal_settings.viewport_scale),
                 nameof(khaoz_render_temporal_settings.upscale_ratio),
                 nameof(khaoz_render_temporal_settings.display_over_internal),
                 nameof(khaoz_render_temporal_settings.cut_distance),
                 nameof(khaoz_render_temporal_settings.turn_cut),
                 nameof(khaoz_render_temporal_settings.preset),
                 nameof(khaoz_render_temporal_settings.history_detail),
                 nameof(khaoz_render_temporal_settings.ao_radius),
                 nameof(khaoz_render_temporal_settings.ao_strength),
                 nameof(khaoz_render_temporal_settings.fused_transforms),
                 nameof(khaoz_render_temporal_settings.detail_fallback)]);
            CheckNativeLayout<khaoz_render_temporal_diagnostics>(native, ref member,
                [nameof(khaoz_render_temporal_diagnostics.frame_index),
                 nameof(khaoz_render_temporal_diagnostics.resolve_index),
                 nameof(khaoz_render_temporal_diagnostics.phase),
                 nameof(khaoz_render_temporal_diagnostics.phase_count),
                 nameof(khaoz_render_temporal_diagnostics.jitter_x),
                 nameof(khaoz_render_temporal_diagnostics.jitter_y),
                 nameof(khaoz_render_temporal_diagnostics.keyed_rigid),
                 nameof(khaoz_render_temporal_diagnostics.collisions),
                 nameof(khaoz_render_temporal_diagnostics.history_valid),
                 nameof(khaoz_render_temporal_diagnostics.last_reset),
                 nameof(khaoz_render_temporal_diagnostics.internal_width),
                 nameof(khaoz_render_temporal_diagnostics.internal_height),
                 nameof(khaoz_render_temporal_diagnostics.display_width),
                 nameof(khaoz_render_temporal_diagnostics.display_height),
                 nameof(khaoz_render_temporal_diagnostics.preset),
                 nameof(khaoz_render_temporal_diagnostics.history_detail),
                 nameof(khaoz_render_temporal_diagnostics.detail_fallback),
                 nameof(khaoz_render_temporal_diagnostics.debug_mode),
                 nameof(khaoz_render_temporal_diagnostics.aa_mode),
                 nameof(khaoz_render_temporal_diagnostics.active),
                 nameof(khaoz_render_temporal_diagnostics.read_index),
                 nameof(khaoz_render_temporal_diagnostics.write_index),
                 nameof(khaoz_render_temporal_diagnostics.generation),
                 nameof(khaoz_render_temporal_diagnostics.allocated),
                 nameof(khaoz_render_temporal_diagnostics.motion_upload_bytes),
                 nameof(khaoz_render_temporal_diagnostics.lit_visibility)]);
            CheckNativeLayout<khaoz_render_prepare_results>(native, ref member,
                [nameof(khaoz_render_prepare_results.packet_digest),
                 nameof(khaoz_render_prepare_results.block_count),
                 nameof(khaoz_render_prepare_results.rigid_instance_count)]);
            CheckNativeLayout<khaoz_render_record_results>(native, ref member,
                [nameof(khaoz_render_record_results.recorded_pass_count),
                 nameof(khaoz_render_record_results.recorded_draw_count),
                 nameof(khaoz_render_record_results.scene_draw_count),
                 nameof(khaoz_render_record_results.drawn_rigid_instance_count),
                 nameof(khaoz_render_record_results.visible_rigid_instance_count),
                 nameof(khaoz_render_record_results.culled_rigid_instance_count),
                 nameof(khaoz_render_record_results.shadow_only_rigid_instance_count),
                 nameof(khaoz_render_record_results.rigid_instance_upload_bytes),
                 nameof(khaoz_render_record_results.rigid_triangle_count)]);
            CheckNativeLayout<khaoz_render_program_key>(native, ref member,
                [nameof(khaoz_render_program_key.id), nameof(khaoz_render_program_key.variant),
                 nameof(khaoz_render_program_key.id_bytes), nameof(khaoz_render_program_key.variant_bytes)]);
            CheckNativeLayout<khaoz_render_program_record>(native, ref member,
                [nameof(khaoz_render_program_record.key), nameof(khaoz_render_program_record.vertex),
                 nameof(khaoz_render_program_record.fragment), nameof(khaoz_render_program_record.compute),
                 nameof(khaoz_render_program_record.bindings), nameof(khaoz_render_program_record.binding_count),
                 nameof(khaoz_render_program_record.workgroup_x), nameof(khaoz_render_program_record.workgroup_y),
                 nameof(khaoz_render_program_record.workgroup_z)]);
            CheckNativeLayout<khaoz_render_program_table>(native, ref member,
                [nameof(khaoz_render_program_table.size), nameof(khaoz_render_program_table.version),
                 nameof(khaoz_render_program_table.programs), nameof(khaoz_render_program_table.program_count),
                 nameof(khaoz_render_program_table.payload_kind), nameof(khaoz_render_program_table.options)]);
            CheckNativeLayout<khaoz_render_program_refusal>(native, ref member,
                [nameof(khaoz_render_program_refusal.render), nameof(khaoz_render_program_refusal.program_key),
                 nameof(khaoz_render_program_refusal.program_index), nameof(khaoz_render_program_refusal.gpu_status),
                 nameof(khaoz_render_program_refusal.gpu_refusal)]);
            CheckNativeLayout<khaoz_render_program_result>(native, ref member,
                [nameof(khaoz_render_program_result.program), nameof(khaoz_render_program_result.refusal)]);
            Assert.Equal(uint.MaxValue, native(member));
        }
        finally
        {
            NativeLibrary.Free(library);
        }
    }
}
