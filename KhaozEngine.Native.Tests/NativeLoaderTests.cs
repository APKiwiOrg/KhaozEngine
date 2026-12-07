using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Threading;
using System.Threading.Tasks;
using KhaozEngine.Native.Interop;
using Xunit;

namespace KhaozEngine.Tests.Native;

public sealed class NativeLoaderTests
{
    [Theory]
    [Trait("Issue", "2042")]
    [InlineData("ubuntu.26.04-x64", Architecture.X64, true, "linux-x64")]
    [InlineData("ubuntu.26.04-x64", Architecture.Arm64, true, "linux-arm64")]
    [InlineData("linux-musl-x64", Architecture.X64, true, null)]
    [InlineData("alpine.3.24-arm64", Architecture.Arm64, true, null)]
    [InlineData("linux-x64", Architecture.X64, false, null)]
    [InlineData("linux-x86", Architecture.X86, true, null)]
    public void LinuxAssetsUseThePortableGlibcRid(string runtimeIdentifier, Architecture architecture,
        bool glibcAvailable, string? expected)
        => Assert.Equal(expected, NativeRuntimeRid.GetLinuxAssetRid(runtimeIdentifier, architecture, glibcAvailable));

    [NativeFact]
    public Task LoaderRefusesUninstalledLibrary() => RunProbe("absent");

    [NativeFact]
    public Task LoaderRefusesWhenHostResolutionFails() => RunProbe("host-load-failure");

    [NativeFact]
    public Task LoaderRefusesStaleAbi() => RunProbe("stale", "khaoz_native_stale_abi_fixture");

    [NativeFact]
    public Task LoaderRefusesMissingDiagnosticExport() => RunProbe("missing-export", "khaoz_native_missing_export_fixture");

    [NativeFact]
    public Task LoaderRefusesMissingAbiExport() => RunProbe("missing-abi", "khaoz_native_missing_abi_fixture");

    [NativeFact]
    public Task LastErrorIsThreadLocal() => RunProbe("diagnostics", "khaoz_native_diagnostics_fixture");

    [NativeFact]
    public Task LastErrorIsValidUtf8() => RunProbe("diagnostics-utf8", "khaoz_native_diagnostics_fixture");

    [NativeTheory]
    [InlineData(false)]
    [InlineData(true)]
    public Task LoaderAcceptsCurrentAbi(bool flattened) => RunProbe("current", "khaoz_native", flattened);

    [NativeFact]
    public Task ChildResolvesStagedLibraryFromTestOutput()
    {
        string output = AppContext.BaseDirectory;
        string file = LibraryFileName("khaoz_native");
        Assert.True(File.Exists(Path.Combine(output, file)));
        Assert.True(File.Exists(AssetPath("khaoz_native")));
        return RunChild(output, output, "current");
    }

    [NativeTheory]
    [InlineData(null)]
    [InlineData("0")]
    [InlineData("1")]
    public Task NativeGateHonorsOptIn(string? value)
        => RunProbe("native-gate", value == "1" ? null : "khaoz_native", argument: value);

    [NativeTheory]
    [InlineData("empty", true)]
    [InlineData("empty", false)]
    [InlineData("null", true)]
    [InlineData("throw", false)]
    public Task DeferredNativeTheoryReportsFailure(string source, bool installed)
        => RunProbe(installed ? "native-deferred-ready" : "native-deferred-missing",
            installed ? "khaoz_native" : null, argument: source);

    [NativeTheory]
    [InlineData(0u, true)]
    [InlineData(1u, false)]
    public unsafe void LayoutComparisonUsesNativeSizeAndOffsets(uint fixture, bool matches)
    {
        nint library = NativeLibrary.Load(AssetPath("khaoz_native_abi_layout_fixture"));
        try
        {
            var layout = (delegate* unmanaged[Cdecl]<uint, uint, uint>)NativeLibrary.GetExport(library, "khaoz_test_abi_layout");
            Assert.Equal((uint)Unsafe.SizeOf<LayoutRecord>(), layout(fixture, 0));
            uint[] nativeOffsets = [layout(fixture, 1), layout(fixture, 2), layout(fixture, 3)];
            uint[] managedOffsets = [
                OffsetOf(nameof(LayoutRecord.Kind)),
                OffsetOf(nameof(LayoutRecord.Flags)),
                OffsetOf(nameof(LayoutRecord.Handle)),
            ];
            if (matches)
                Assert.Equal(managedOffsets, nativeOffsets);
            else
                Assert.NotEqual<uint>(managedOffsets, nativeOffsets);
        }
        finally
        {
            NativeLibrary.Free(library);
        }
    }

    [NativeFact]
    public unsafe void GpuBindingsMatchNativeLayout()
    {
        nint library = NativeLibrary.Load(AssetPath("khaoz_native_abi_layout_fixture"));
        try
        {
            var native = (delegate* unmanaged[Cdecl]<uint, uint>)NativeLibrary.GetExport(library, "khaoz_test_gpu_abi_layout");
            uint member = 0;
            CheckNativeLayout<khaoz_gpu_device_desc>(native, ref member,
                [nameof(khaoz_gpu_device_desc.size), nameof(khaoz_gpu_device_desc.version),
                 nameof(khaoz_gpu_device_desc.validation), nameof(khaoz_gpu_device_desc.adapter_name),
                 nameof(khaoz_gpu_device_desc.select_adapter), nameof(khaoz_gpu_device_desc.selection_context),
                 nameof(khaoz_gpu_device_desc.validation_sink), nameof(khaoz_gpu_device_desc.validation_context)]);
            CheckNativeLayout<khaoz_gpu_device_desc_v2>(native, ref member,
                [nameof(khaoz_gpu_device_desc_v2.legacy), nameof(khaoz_gpu_device_desc_v2.frames_in_flight),
                 nameof(khaoz_gpu_device_desc_v2.reserved)]);
            CheckNativeLayout<khaoz_gpu_adapter>(native, ref member,
                [nameof(khaoz_gpu_adapter.name), nameof(khaoz_gpu_adapter.rejection),
                 nameof(khaoz_gpu_adapter.persistent_id), nameof(khaoz_gpu_adapter.adapter_class),
                 nameof(khaoz_gpu_adapter.software_adapter), nameof(khaoz_gpu_adapter.window_reason),
                 nameof(khaoz_gpu_adapter.reserved)]);
            CheckNativeLayout<khaoz_gpu_buffer_desc>(native, ref member,
                [nameof(khaoz_gpu_buffer_desc.size), nameof(khaoz_gpu_buffer_desc.version),
                 nameof(khaoz_gpu_buffer_desc.size_bytes), nameof(khaoz_gpu_buffer_desc.usage)]);
            CheckNativeLayout<khaoz_gpu_dynamic_offset_refusal>(native, ref member,
                [nameof(khaoz_gpu_dynamic_offset_refusal.ring_base), nameof(khaoz_gpu_dynamic_offset_refusal.range_offset),
                 nameof(khaoz_gpu_dynamic_offset_refusal.caller_offset), nameof(khaoz_gpu_dynamic_offset_refusal.range_bytes),
                 nameof(khaoz_gpu_dynamic_offset_refusal.segment_stride)]);
            CheckNativeLayout<khaoz_gpu_refusal>(native, ref member,
                [nameof(khaoz_gpu_refusal.reason), nameof(khaoz_gpu_refusal.driver_result), nameof(khaoz_gpu_refusal.subject),
                 nameof(khaoz_gpu_refusal.expected_owner), nameof(khaoz_gpu_refusal.actual_owner),
                 nameof(khaoz_gpu_refusal.expected_kind), nameof(khaoz_gpu_refusal.actual_kind),
                 nameof(khaoz_gpu_refusal.existing_map_mode), nameof(khaoz_gpu_refusal.requested_map_mode),
                 nameof(khaoz_gpu_refusal.invalid_value), nameof(khaoz_gpu_refusal.shader_stage),
                 nameof(khaoz_gpu_refusal.binding), nameof(khaoz_gpu_refusal.required_usage), nameof(khaoz_gpu_refusal.limit),
                 nameof(khaoz_gpu_refusal.driver_call), nameof(khaoz_gpu_refusal.dynamic_offset)]);
            CheckNativeLayout<khaoz_gpu_device_info>(native, ref member,
                [nameof(khaoz_gpu_device_info.adapter_name), nameof(khaoz_gpu_device_info.validation_armed),
                 nameof(khaoz_gpu_device_info.validation_errors), nameof(khaoz_gpu_device_info.software_adapter),
                 nameof(khaoz_gpu_device_info.device_lost), nameof(khaoz_gpu_device_info.sampler_anisotropy),
                 nameof(khaoz_gpu_device_info.sampler_lod_bias), nameof(khaoz_gpu_device_info.shader_float_controls),
                 nameof(khaoz_gpu_device_info.color_attachment_formats),
                 nameof(khaoz_gpu_device_info.sampled_color_attachment_formats),
                 nameof(khaoz_gpu_device_info.depth_attachment_formats),
                 nameof(khaoz_gpu_device_info.sampled_depth_attachment_formats),
                 nameof(khaoz_gpu_device_info.max_color_attachments),
                 nameof(khaoz_gpu_device_info.max_render_texture_dimension)]);
            CheckNativeLayout<khaoz_gpu_device_info_v2>(native, ref member,
                [nameof(khaoz_gpu_device_info_v2.size), nameof(khaoz_gpu_device_info_v2.version),
                 nameof(khaoz_gpu_device_info_v2.legacy), nameof(khaoz_gpu_device_info_v2.max_fragment_storage_buffers)]);
            CheckNativeLayout<khaoz_gpu_attachment_sample_counts>(native, ref member,
                [nameof(khaoz_gpu_attachment_sample_counts.color), nameof(khaoz_gpu_attachment_sample_counts.sampled_color),
                 nameof(khaoz_gpu_attachment_sample_counts.depth), nameof(khaoz_gpu_attachment_sample_counts.sampled_depth)]);
            CheckNativeLayout<khaoz_gpu_device_info_v3>(native, ref member,
                [nameof(khaoz_gpu_device_info_v3.size), nameof(khaoz_gpu_device_info_v3.version),
                 nameof(khaoz_gpu_device_info_v3.legacy), nameof(khaoz_gpu_device_info_v3.max_fragment_storage_buffers),
                 nameof(khaoz_gpu_device_info_v3.max_storage_buffer_range_bytes), nameof(khaoz_gpu_device_info_v3.features),
                 nameof(khaoz_gpu_device_info_v3.sample_count_mask), nameof(khaoz_gpu_device_info_v3.timestamp_valid_bits),
                 nameof(khaoz_gpu_device_info_v3.timestamp_period_bits), nameof(khaoz_gpu_device_info_v3.diagnostics_available),
                 nameof(khaoz_gpu_device_info_v3.storage_texture_formats), nameof(khaoz_gpu_device_info_v3.attachment_samples)]);
            CheckNativeLayout<khaoz_gpu_device_diagnostic_desc>(native, ref member,
                [nameof(khaoz_gpu_device_diagnostic_desc.size),
                 nameof(khaoz_gpu_device_diagnostic_desc.version),
                 nameof(khaoz_gpu_device_diagnostic_desc.legacy),
                 nameof(khaoz_gpu_device_diagnostic_desc.backend),
                 nameof(khaoz_gpu_device_diagnostic_desc.diagnostic_features),
                 nameof(khaoz_gpu_device_diagnostic_desc.frames_in_flight)]);
            CheckNativeLayout<khaoz_gpu_borrowed_window_desc>(native, ref member,
                [nameof(khaoz_gpu_borrowed_window_desc.size),
                 nameof(khaoz_gpu_borrowed_window_desc.version),
                 nameof(khaoz_gpu_borrowed_window_desc.kind),
                 nameof(khaoz_gpu_borrowed_window_desc.reserved),
                 nameof(khaoz_gpu_borrowed_window_desc.window),
                 nameof(khaoz_gpu_borrowed_window_desc.display_or_module)]);
            CheckNativeLayout<khaoz_gpu_device_windowed_desc>(native, ref member,
                [nameof(khaoz_gpu_device_windowed_desc.size),
                 nameof(khaoz_gpu_device_windowed_desc.version),
                 nameof(khaoz_gpu_device_windowed_desc.width),
                 nameof(khaoz_gpu_device_windowed_desc.height),
                 nameof(khaoz_gpu_device_windowed_desc.flags),
                 nameof(khaoz_gpu_device_windowed_desc.reserved),
                 nameof(khaoz_gpu_device_windowed_desc.window),
                 nameof(khaoz_gpu_device_windowed_desc.startup)]);
            CheckNativeLayout<khaoz_gpu_presentation_snapshot>(native, ref member,
                [nameof(khaoz_gpu_presentation_snapshot.size),
                 nameof(khaoz_gpu_presentation_snapshot.version),
                 nameof(khaoz_gpu_presentation_snapshot.framebuffer),
                 nameof(khaoz_gpu_presentation_snapshot.generation),
                 nameof(khaoz_gpu_presentation_snapshot.sequence),
                 nameof(khaoz_gpu_presentation_snapshot.acquisitions),
                 nameof(khaoz_gpu_presentation_snapshot.image_submissions),
                 nameof(khaoz_gpu_presentation_snapshot.presents),
                 nameof(khaoz_gpu_presentation_snapshot.width),
                 nameof(khaoz_gpu_presentation_snapshot.height),
                 nameof(khaoz_gpu_presentation_snapshot.format),
                 nameof(khaoz_gpu_presentation_snapshot.flags),
                 nameof(khaoz_gpu_presentation_snapshot.driver_result),
                 nameof(khaoz_gpu_presentation_snapshot.reserved)]);
            CheckNativeLayout<khaoz_gpu_presentation_config>(native, ref member,
                [nameof(khaoz_gpu_presentation_config.size),
                 nameof(khaoz_gpu_presentation_config.version),
                 nameof(khaoz_gpu_presentation_config.fields),
                 nameof(khaoz_gpu_presentation_config.width),
                 nameof(khaoz_gpu_presentation_config.height),
                 nameof(khaoz_gpu_presentation_config.vsync),
                 nameof(khaoz_gpu_presentation_config.capture)]);
            CheckNativeLayout<khaoz_gpu_timestamp_pool_desc>(native, ref member,
                [nameof(khaoz_gpu_timestamp_pool_desc.size),
                 nameof(khaoz_gpu_timestamp_pool_desc.version),
                 nameof(khaoz_gpu_timestamp_pool_desc.capacity)]);
            CheckNativeLayout<khaoz_gpu_timestamp_command_desc>(native, ref member,
                [nameof(khaoz_gpu_timestamp_command_desc.size),
                 nameof(khaoz_gpu_timestamp_command_desc.version),
                 nameof(khaoz_gpu_timestamp_command_desc.pool),
                 nameof(khaoz_gpu_timestamp_command_desc.operation),
                 nameof(khaoz_gpu_timestamp_command_desc.value)]);
            CheckNativeLayout<khaoz_gpu_timestamp_resolve_desc>(native, ref member,
                [nameof(khaoz_gpu_timestamp_resolve_desc.size),
                 nameof(khaoz_gpu_timestamp_resolve_desc.version),
                 nameof(khaoz_gpu_timestamp_resolve_desc.fence),
                 nameof(khaoz_gpu_timestamp_resolve_desc.ticks),
                 nameof(khaoz_gpu_timestamp_resolve_desc.tick_capacity)]);
            CheckNativeLayout<khaoz_gpu_timestamp_resolve_result>(native, ref member,
                [nameof(khaoz_gpu_timestamp_resolve_result.size),
                 nameof(khaoz_gpu_timestamp_resolve_result.version),
                 nameof(khaoz_gpu_timestamp_resolve_result.status),
                 nameof(khaoz_gpu_timestamp_resolve_result.written_ticks),
                 nameof(khaoz_gpu_timestamp_resolve_result.period_bits)]);
            CheckNativeLayout<khaoz_gpu_diagnostic_read_desc>(native, ref member,
                [nameof(khaoz_gpu_diagnostic_read_desc.size),
                 nameof(khaoz_gpu_diagnostic_read_desc.version),
                 nameof(khaoz_gpu_diagnostic_read_desc.kind),
                 nameof(khaoz_gpu_diagnostic_read_desc.byte_capacity),
                 nameof(khaoz_gpu_diagnostic_read_desc.bytes),
                 nameof(khaoz_gpu_diagnostic_read_desc.max_executables),
                 nameof(khaoz_gpu_diagnostic_read_desc.max_statistics_per_executable),
                 nameof(khaoz_gpu_diagnostic_read_desc.max_total_statistics),
                 nameof(khaoz_gpu_diagnostic_read_desc.max_text_utf8_bytes),
                 nameof(khaoz_gpu_diagnostic_read_desc.max_compiler_flags_utf8_bytes),
                 nameof(khaoz_gpu_diagnostic_read_desc.max_enumeration_attempts)]);
            CheckNativeLayout<khaoz_gpu_diagnostic_read_result>(native, ref member,
                [nameof(khaoz_gpu_diagnostic_read_result.size),
                 nameof(khaoz_gpu_diagnostic_read_result.version),
                 nameof(khaoz_gpu_diagnostic_read_result.status),
                 nameof(khaoz_gpu_diagnostic_read_result.reason),
                 nameof(khaoz_gpu_diagnostic_read_result.written_bytes),
                 nameof(khaoz_gpu_diagnostic_read_result.required_bytes)]);
            CheckNativeLayout<khaoz_gpu_texture_resolve_desc>(native, ref member,
                [nameof(khaoz_gpu_texture_resolve_desc.size), nameof(khaoz_gpu_texture_resolve_desc.version),
                 nameof(khaoz_gpu_texture_resolve_desc.source), nameof(khaoz_gpu_texture_resolve_desc.destination),
                 nameof(khaoz_gpu_texture_resolve_desc.preserve_source)]);
            CheckNativeLayout<khaoz_gpu_texture_desc>(native, ref member,
                [nameof(khaoz_gpu_texture_desc.size), nameof(khaoz_gpu_texture_desc.version),
                 nameof(khaoz_gpu_texture_desc.width), nameof(khaoz_gpu_texture_desc.height),
                 nameof(khaoz_gpu_texture_desc.mip_levels), nameof(khaoz_gpu_texture_desc.array_layers),
                 nameof(khaoz_gpu_texture_desc.format), nameof(khaoz_gpu_texture_desc.usage),
                 nameof(khaoz_gpu_texture_desc.sample_count), nameof(khaoz_gpu_texture_desc.is_array)]);
            CheckNativeLayout<khaoz_gpu_texture_region>(native, ref member,
                [nameof(khaoz_gpu_texture_region.size), nameof(khaoz_gpu_texture_region.version),
                 nameof(khaoz_gpu_texture_region.mip_level), nameof(khaoz_gpu_texture_region.array_layer),
                 nameof(khaoz_gpu_texture_region.x), nameof(khaoz_gpu_texture_region.y),
                 nameof(khaoz_gpu_texture_region.width), nameof(khaoz_gpu_texture_region.height)]);
            CheckNativeLayout<khaoz_gpu_texture_copy_desc>(native, ref member,
                [nameof(khaoz_gpu_texture_copy_desc.size), nameof(khaoz_gpu_texture_copy_desc.version),
                 nameof(khaoz_gpu_texture_copy_desc.source_mip), nameof(khaoz_gpu_texture_copy_desc.source_layer),
                 nameof(khaoz_gpu_texture_copy_desc.target_mip), nameof(khaoz_gpu_texture_copy_desc.target_layer),
                 nameof(khaoz_gpu_texture_copy_desc.width), nameof(khaoz_gpu_texture_copy_desc.height)]);
            CheckNativeLayout<khaoz_gpu_texture_mapping>(native, ref member,
                [nameof(khaoz_gpu_texture_mapping.data), nameof(khaoz_gpu_texture_mapping.row_pitch),
                 nameof(khaoz_gpu_texture_mapping.size_bytes)]);
            CheckNativeLayout<khaoz_gpu_sampler_desc>(native, ref member,
                [nameof(khaoz_gpu_sampler_desc.size), nameof(khaoz_gpu_sampler_desc.version),
                 nameof(khaoz_gpu_sampler_desc.filter), nameof(khaoz_gpu_sampler_desc.address_u),
                 nameof(khaoz_gpu_sampler_desc.address_v), nameof(khaoz_gpu_sampler_desc.address_w),
                 nameof(khaoz_gpu_sampler_desc.max_anisotropy), nameof(khaoz_gpu_sampler_desc.mip_lod_bias)]);
            CheckNativeLayout<khaoz_gpu_shader_stage_desc>(native, ref member,
                [nameof(khaoz_gpu_shader_stage_desc.size), nameof(khaoz_gpu_shader_stage_desc.version),
                 nameof(khaoz_gpu_shader_stage_desc.spirv), nameof(khaoz_gpu_shader_stage_desc.entry_point),
                 nameof(khaoz_gpu_shader_stage_desc.spirv_bytes), nameof(khaoz_gpu_shader_stage_desc.entry_point_bytes),
                 nameof(khaoz_gpu_shader_stage_desc.precise)]);
            CheckNativeLayout<khaoz_gpu_shader_binding>(native, ref member,
                [nameof(khaoz_gpu_shader_binding.size), nameof(khaoz_gpu_shader_binding.version),
                 nameof(khaoz_gpu_shader_binding.set), nameof(khaoz_gpu_shader_binding.binding),
                 nameof(khaoz_gpu_shader_binding.kind)]);
            CheckNativeLayout<khaoz_gpu_shader_program_desc>(native, ref member,
                [nameof(khaoz_gpu_shader_program_desc.size), nameof(khaoz_gpu_shader_program_desc.version),
                 nameof(khaoz_gpu_shader_program_desc.vertex), nameof(khaoz_gpu_shader_program_desc.fragment),
                 nameof(khaoz_gpu_shader_program_desc.bindings), nameof(khaoz_gpu_shader_program_desc.binding_count)]);
            CheckNativeLayout<khaoz_gpu_resource_layout_element>(native, ref member,
                [nameof(khaoz_gpu_resource_layout_element.size), nameof(khaoz_gpu_resource_layout_element.version),
                 nameof(khaoz_gpu_resource_layout_element.kind), nameof(khaoz_gpu_resource_layout_element.stages),
                 nameof(khaoz_gpu_resource_layout_element.dynamic_offset)]);
            CheckNativeLayout<khaoz_gpu_resource_layout_desc>(native, ref member,
                [nameof(khaoz_gpu_resource_layout_desc.size), nameof(khaoz_gpu_resource_layout_desc.version),
                 nameof(khaoz_gpu_resource_layout_desc.elements), nameof(khaoz_gpu_resource_layout_desc.element_count)]);
            CheckNativeLayout<khaoz_gpu_resource_binding>(native, ref member,
                [nameof(khaoz_gpu_resource_binding.size), nameof(khaoz_gpu_resource_binding.version),
                 nameof(khaoz_gpu_resource_binding.resource), nameof(khaoz_gpu_resource_binding.offset),
                 nameof(khaoz_gpu_resource_binding.range_bytes)]);
            CheckNativeLayout<khaoz_gpu_resource_set_desc>(native, ref member,
                [nameof(khaoz_gpu_resource_set_desc.size), nameof(khaoz_gpu_resource_set_desc.version),
                 nameof(khaoz_gpu_resource_set_desc.layout), nameof(khaoz_gpu_resource_set_desc.bindings),
                 nameof(khaoz_gpu_resource_set_desc.binding_count)]);
            CheckNativeLayout<khaoz_gpu_vertex_binding>(native, ref member,
                [nameof(khaoz_gpu_vertex_binding.size),
                nameof(khaoz_gpu_vertex_binding.version),
                nameof(khaoz_gpu_vertex_binding.stride),
                nameof(khaoz_gpu_vertex_binding.per_instance)]);
            CheckNativeLayout<khaoz_gpu_vertex_attribute>(native, ref member,
                [nameof(khaoz_gpu_vertex_attribute.size),
                nameof(khaoz_gpu_vertex_attribute.version),
                nameof(khaoz_gpu_vertex_attribute.binding),
                nameof(khaoz_gpu_vertex_attribute.offset),
                nameof(khaoz_gpu_vertex_attribute.format)]);
            CheckNativeLayout<khaoz_gpu_pipeline_attachment>(native, ref member,
                [nameof(khaoz_gpu_pipeline_attachment.size),
                nameof(khaoz_gpu_pipeline_attachment.version),
                nameof(khaoz_gpu_pipeline_attachment.format),
                nameof(khaoz_gpu_pipeline_attachment.blend_enabled),
                nameof(khaoz_gpu_pipeline_attachment.source_color),
                nameof(khaoz_gpu_pipeline_attachment.destination_color),
                nameof(khaoz_gpu_pipeline_attachment.color_operation),
                nameof(khaoz_gpu_pipeline_attachment.source_alpha),
                nameof(khaoz_gpu_pipeline_attachment.destination_alpha),
                nameof(khaoz_gpu_pipeline_attachment.alpha_operation)]);
            CheckNativeLayout<khaoz_gpu_graphics_pipeline_desc>(native, ref member,
                [nameof(khaoz_gpu_graphics_pipeline_desc.size),
                nameof(khaoz_gpu_graphics_pipeline_desc.version),
                nameof(khaoz_gpu_graphics_pipeline_desc.program),
                nameof(khaoz_gpu_graphics_pipeline_desc.layouts),
                nameof(khaoz_gpu_graphics_pipeline_desc.layout_count),
                nameof(khaoz_gpu_graphics_pipeline_desc.vertex_bindings),
                nameof(khaoz_gpu_graphics_pipeline_desc.vertex_binding_count),
                nameof(khaoz_gpu_graphics_pipeline_desc.vertex_attributes),
                nameof(khaoz_gpu_graphics_pipeline_desc.vertex_attribute_count),
                nameof(khaoz_gpu_graphics_pipeline_desc.colors),
                nameof(khaoz_gpu_graphics_pipeline_desc.color_count),
                nameof(khaoz_gpu_graphics_pipeline_desc.has_depth),
                nameof(khaoz_gpu_graphics_pipeline_desc.depth_format),
                nameof(khaoz_gpu_graphics_pipeline_desc.sample_count),
                nameof(khaoz_gpu_graphics_pipeline_desc.topology),
                nameof(khaoz_gpu_graphics_pipeline_desc.cull),
                nameof(khaoz_gpu_graphics_pipeline_desc.fill),
                nameof(khaoz_gpu_graphics_pipeline_desc.front_face),
                nameof(khaoz_gpu_graphics_pipeline_desc.depth_clip),
                nameof(khaoz_gpu_graphics_pipeline_desc.depth_test),
                nameof(khaoz_gpu_graphics_pipeline_desc.depth_write),
                nameof(khaoz_gpu_graphics_pipeline_desc.depth_compare),
                nameof(khaoz_gpu_graphics_pipeline_desc.blend_constant)]);
            CheckNativeLayout<khaoz_gpu_framebuffer_desc>(native, ref member,
                [nameof(khaoz_gpu_framebuffer_desc.size),
                nameof(khaoz_gpu_framebuffer_desc.version),
                nameof(khaoz_gpu_framebuffer_desc.colors),
                nameof(khaoz_gpu_framebuffer_desc.color_count),
                nameof(khaoz_gpu_framebuffer_desc.depth)]);
            CheckNativeLayout<khaoz_gpu_attachment_store_desc>(native, ref member,
                [nameof(khaoz_gpu_attachment_store_desc.size),
                nameof(khaoz_gpu_attachment_store_desc.version),
                nameof(khaoz_gpu_attachment_store_desc.discard_color_mask),
                nameof(khaoz_gpu_attachment_store_desc.discard_depth),
                nameof(khaoz_gpu_attachment_store_desc.discard_stencil)]);
            CheckNativeLayout<khaoz_gpu_attachment_clear_state>(native, ref member,
                [nameof(khaoz_gpu_attachment_clear_state.size),
                nameof(khaoz_gpu_attachment_clear_state.version),
                nameof(khaoz_gpu_attachment_clear_state.consumed_batches),
                nameof(khaoz_gpu_attachment_clear_state.pending_color_mask),
                nameof(khaoz_gpu_attachment_clear_state.pending_depth_stencil),
                nameof(khaoz_gpu_attachment_clear_state.reserved)]);
            CheckNativeLayout<khaoz_gpu_color_clear_desc>(native, ref member,
                [nameof(khaoz_gpu_color_clear_desc.size),
                nameof(khaoz_gpu_color_clear_desc.version),
                nameof(khaoz_gpu_color_clear_desc.index),
                nameof(khaoz_gpu_color_clear_desc.red),
                nameof(khaoz_gpu_color_clear_desc.green),
                nameof(khaoz_gpu_color_clear_desc.blue),
                nameof(khaoz_gpu_color_clear_desc.alpha)]);
            CheckNativeLayout<khaoz_gpu_scissor_desc>(native, ref member,
                [nameof(khaoz_gpu_scissor_desc.size),
                nameof(khaoz_gpu_scissor_desc.version),
                nameof(khaoz_gpu_scissor_desc.index),
                nameof(khaoz_gpu_scissor_desc.x),
                nameof(khaoz_gpu_scissor_desc.y),
                nameof(khaoz_gpu_scissor_desc.width),
                nameof(khaoz_gpu_scissor_desc.height)]);
            CheckNativeLayout<khaoz_gpu_draw_desc>(native, ref member,
                [nameof(khaoz_gpu_draw_desc.size),
                nameof(khaoz_gpu_draw_desc.version),
                nameof(khaoz_gpu_draw_desc.vertex_count),
                nameof(khaoz_gpu_draw_desc.instance_count),
                nameof(khaoz_gpu_draw_desc.first_vertex),
                nameof(khaoz_gpu_draw_desc.first_instance)]);
            CheckNativeLayout<khaoz_gpu_draw_indexed_desc>(native, ref member,
                [nameof(khaoz_gpu_draw_indexed_desc.size),
                nameof(khaoz_gpu_draw_indexed_desc.version),
                nameof(khaoz_gpu_draw_indexed_desc.index_count),
                nameof(khaoz_gpu_draw_indexed_desc.instance_count),
                nameof(khaoz_gpu_draw_indexed_desc.first_index),
                nameof(khaoz_gpu_draw_indexed_desc.vertex_offset),
                nameof(khaoz_gpu_draw_indexed_desc.first_instance)]);
            CheckNativeLayout<khaoz_gpu_shader_payload>(native, ref member,
                [nameof(khaoz_gpu_shader_payload.size),
                 nameof(khaoz_gpu_shader_payload.version),
                 nameof(khaoz_gpu_shader_payload.stage),
                 nameof(khaoz_gpu_shader_payload.kind),
                 nameof(khaoz_gpu_shader_payload.bytes),
                 nameof(khaoz_gpu_shader_payload.entry_point),
                 nameof(khaoz_gpu_shader_payload.byte_count),
                 nameof(khaoz_gpu_shader_payload.entry_point_bytes),
                 nameof(khaoz_gpu_shader_payload.precise_math)]);
            CheckNativeLayout<khaoz_gpu_shader_binding_v2>(native, ref member,
                [nameof(khaoz_gpu_shader_binding_v2.size),
                 nameof(khaoz_gpu_shader_binding_v2.version),
                 nameof(khaoz_gpu_shader_binding_v2.set),
                 nameof(khaoz_gpu_shader_binding_v2.binding),
                 nameof(khaoz_gpu_shader_binding_v2.kind),
                 nameof(khaoz_gpu_shader_binding_v2.stages),
                 nameof(khaoz_gpu_shader_binding_v2.metal_index),
                 nameof(khaoz_gpu_shader_binding_v2.metal_namespace)]);
            CheckNativeLayout<khaoz_gpu_compute_program_desc>(native, ref member,
                [nameof(khaoz_gpu_compute_program_desc.size),
                 nameof(khaoz_gpu_compute_program_desc.version),
                 nameof(khaoz_gpu_compute_program_desc.shader),
                 nameof(khaoz_gpu_compute_program_desc.bindings),
                 nameof(khaoz_gpu_compute_program_desc.binding_count),
                 nameof(khaoz_gpu_compute_program_desc.workgroup_x),
                 nameof(khaoz_gpu_compute_program_desc.workgroup_y),
                 nameof(khaoz_gpu_compute_program_desc.workgroup_z)]);
            CheckNativeLayout<khaoz_gpu_graphics_program_desc>(native, ref member,
                [nameof(khaoz_gpu_graphics_program_desc.size),
                 nameof(khaoz_gpu_graphics_program_desc.version),
                 nameof(khaoz_gpu_graphics_program_desc.vertex),
                 nameof(khaoz_gpu_graphics_program_desc.fragment),
                 nameof(khaoz_gpu_graphics_program_desc.bindings),
                 nameof(khaoz_gpu_graphics_program_desc.binding_count)]);
            CheckNativeLayout<khaoz_gpu_compute_pipeline_desc>(native, ref member,
                [nameof(khaoz_gpu_compute_pipeline_desc.size),
                 nameof(khaoz_gpu_compute_pipeline_desc.version),
                 nameof(khaoz_gpu_compute_pipeline_desc.program),
                 nameof(khaoz_gpu_compute_pipeline_desc.layouts),
                 nameof(khaoz_gpu_compute_pipeline_desc.layout_count)]);
            CheckNativeLayout<khaoz_gpu_dispatch_desc>(native, ref member,
                [nameof(khaoz_gpu_dispatch_desc.size),
                 nameof(khaoz_gpu_dispatch_desc.version),
                 nameof(khaoz_gpu_dispatch_desc.group_count_x),
                 nameof(khaoz_gpu_dispatch_desc.group_count_y),
                 nameof(khaoz_gpu_dispatch_desc.group_count_z)]);
            Assert.Equal((uint)khaoz_gpu_pipeline_limit.KHAOZ_GPU_PIPELINE_LIMIT_STAGE_STORAGE_IMAGES, native(member++));
            Assert.Equal((uint)khaoz_gpu_pipeline_limit.KHAOZ_GPU_PIPELINE_LIMIT_LAYOUT_STORAGE_IMAGES, native(member++));
            Assert.Equal((uint)sizeof(ulong), native(member++));
            Assert.Equal((uint)khaoz_gpu_reason.KHAOZ_GPU_REASON_BACKEND_UNAVAILABLE, native(member++));
            Assert.Equal((uint)khaoz_gpu_reason.KHAOZ_GPU_REASON_DIAGNOSTIC_BUDGET, native(member++));
            Assert.Equal((uint)khaoz_gpu_reason.KHAOZ_GPU_REASON_TEXTURE_FORMAT_USAGE, native(member++));
            Assert.Equal((uint)khaoz_gpu_reason.KHAOZ_GPU_REASON_MULTISAMPLED_TRANSFER_IMAGE, native(member++));
            CheckNativeLayout<khaoz_gpu_compiler_read_counts>(native, ref member,
                [nameof(khaoz_gpu_compiler_read_counts.size), nameof(khaoz_gpu_compiler_read_counts.version),
                 nameof(khaoz_gpu_compiler_read_counts.flags), nameof(khaoz_gpu_compiler_read_counts.executable_count),
                 nameof(khaoz_gpu_compiler_read_counts.total_statistics),
                 nameof(khaoz_gpu_compiler_read_counts.refused_executable_index),
                 nameof(khaoz_gpu_compiler_read_counts.refused_count)]);
            CheckNativeLayout<khaoz_gpu_device_diagnostic_info>(native, ref member,
                [nameof(khaoz_gpu_device_diagnostic_info.size),
                 nameof(khaoz_gpu_device_diagnostic_info.version),
                 nameof(khaoz_gpu_device_diagnostic_info.driver_version),
                 nameof(khaoz_gpu_device_diagnostic_info.capture_flags),
                 nameof(khaoz_gpu_device_diagnostic_info.adapter_id)]);
            CheckNativeLayout<khaoz_gpu_pipeline_witness_desc>(native, ref member,
                [nameof(khaoz_gpu_pipeline_witness_desc.size),
                 nameof(khaoz_gpu_pipeline_witness_desc.version),
                 nameof(khaoz_gpu_pipeline_witness_desc.json),
                 nameof(khaoz_gpu_pipeline_witness_desc.json_bytes)]);
            CheckNativeLayout<khaoz_gpu_device_counters>(native, ref member,
                [nameof(khaoz_gpu_device_counters.size),
                 nameof(khaoz_gpu_device_counters.version),
                 nameof(khaoz_gpu_device_counters.frames_begun),
                 nameof(khaoz_gpu_device_counters.drain_count),
                 nameof(khaoz_gpu_device_counters.drain_ns),
                 nameof(khaoz_gpu_device_counters.backpressure_stall_count),
                 nameof(khaoz_gpu_device_counters.backpressure_stall_ns),
                 nameof(khaoz_gpu_device_counters.off_timeline_deferred),
                 nameof(khaoz_gpu_device_counters.off_timeline_outstanding),
                 nameof(khaoz_gpu_device_counters.acquire_wait_count),
                 nameof(khaoz_gpu_device_counters.acquire_wait_ns)]);
            Assert.Equal(0u, native(member));
        }
        finally
        {
            NativeLibrary.Free(library);
        }
    }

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
                 nameof(khaoz_render_renderer_desc.device), nameof(khaoz_render_renderer_desc.backend)]);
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
                [nameof(khaoz_render_rigid_instance.mesh_token),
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
            CheckNativeLayout<khaoz_render_prepare_results>(native, ref member,
                [nameof(khaoz_render_prepare_results.packet_digest),
                 nameof(khaoz_render_prepare_results.block_count),
                 nameof(khaoz_render_prepare_results.rigid_instance_count)]);
            CheckNativeLayout<khaoz_render_record_results>(native, ref member,
                [nameof(khaoz_render_record_results.recorded_pass_count),
                 nameof(khaoz_render_record_results.recorded_draw_count)]);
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

    private static unsafe void CheckNativeLayout<T>(delegate* unmanaged[Cdecl]<uint, uint> native,
        ref uint member, string[] fields) where T : unmanaged
    {
        Assert.Equal((uint)Unsafe.SizeOf<T>(), native(member++));
        foreach (string field in fields)
            Assert.Equal((uint)Marshal.OffsetOf<T>(field), native(member++));
    }

    [NativeFact]
    public void AudioStatusLayoutPreservesAbi5Offsets()
    {
        Assert.Equal(56, Unsafe.SizeOf<khaoz_audio_status>());
        int[] offsets = [
            (int)Marshal.OffsetOf<khaoz_audio_status>(nameof(khaoz_audio_status.frames_mixed)),
            (int)Marshal.OffsetOf<khaoz_audio_status>(nameof(khaoz_audio_status.sink_frames)),
            (int)Marshal.OffsetOf<khaoz_audio_status>(nameof(khaoz_audio_status.sink_silence_frames)),
            (int)Marshal.OffsetOf<khaoz_audio_status>(nameof(khaoz_audio_status.music_underrun_frames)),
            (int)Marshal.OffsetOf<khaoz_audio_status>(nameof(khaoz_audio_status.music_state)),
            (int)Marshal.OffsetOf<khaoz_audio_status>(nameof(khaoz_audio_status.music_decode_reason)),
            (int)Marshal.OffsetOf<khaoz_audio_status>(nameof(khaoz_audio_status.active_one_shots)),
            (int)Marshal.OffsetOf<khaoz_audio_status>(nameof(khaoz_audio_status.active_loops)),
            (int)Marshal.OffsetOf<khaoz_audio_status>(nameof(khaoz_audio_status.device_available)),
            (int)Marshal.OffsetOf<khaoz_audio_status>(nameof(khaoz_audio_status.device_backend)),
        ];
        Assert.Equal(new[] { 0, 8, 16, 24, 32, 36, 40, 44, 48, 52 }, offsets);
    }

    private static uint OffsetOf(string field) => (uint)Marshal.OffsetOf<LayoutRecord>(field);

    [StructLayout(LayoutKind.Sequential)]
    private struct LayoutRecord
    {
        public uint Kind;
        public uint Flags;
        public ulong Handle;
    }

    private static string AssetPath(string name) => name == "khaoz_native"
        ? Path.Combine(AppContext.BaseDirectory, "runtimes", RuntimeInformation.RuntimeIdentifier, "native", LibraryFileName(name))
        : Path.Combine(AppContext.BaseDirectory, "NativeTestAssets", LibraryFileName(name));

    private static string LibraryFileName(string name) => OperatingSystem.IsWindows() ? name + ".dll"
        : OperatingSystem.IsMacOS() ? "lib" + name + ".dylib" : "lib" + name + ".so";

    private static async Task RunProbe(string scenario, string? asset = null, bool flattened = false, string? argument = null)
    {
        DirectoryInfo probeDirectory = Directory.CreateTempSubdirectory("ke-native-abi-");
        try
        {
            string output = AppContext.BaseDirectory;
            string nativeFile = LibraryFileName("khaoz_native");
            foreach (string source in Directory.EnumerateFiles(output))
            {
                string name = Path.GetFileName(source);
                if (name != nativeFile)
                    File.Copy(source, Path.Combine(probeDirectory.FullName, name));
            }

            string rid = RuntimeInformation.RuntimeIdentifier;
            string nativeDirectory = flattened ? probeDirectory.FullName
                : Path.Combine(probeDirectory.FullName, "runtimes", rid, "native");
            Directory.CreateDirectory(nativeDirectory);
            if (asset is not null)
                File.Copy(AssetPath(asset), Path.Combine(nativeDirectory, nativeFile));

            await RunChild(probeDirectory.FullName, probeDirectory.CreateSubdirectory("working").FullName, scenario,
                scenario == "absent" ? AssetPath("khaoz_native") : argument);
        }
        finally
        {
            probeDirectory.Delete(recursive: true);
        }
    }

    private static async Task RunChild(string assemblyDirectory, string workingDirectory, string scenario, string? argument = null)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        start.Environment.Remove("LD_LIBRARY_PATH");
        start.Environment.Remove("DYLD_LIBRARY_PATH");
        start.Environment.Remove("DYLD_FALLBACK_LIBRARY_PATH");
        start.ArgumentList.Add(Path.Combine(assemblyDirectory, typeof(NativeLoaderTests).Assembly.GetName().Name + ".dll"));
        start.ArgumentList.Add(scenario);
        if (argument is not null)
            start.ArgumentList.Add(argument);
        if (scenario == "native-gate")
        {
            if (argument is null)
                start.Environment.Remove("KE_NATIVE_TESTS");
            else
                start.Environment["KE_NATIVE_TESTS"] = argument;
        }
        using Process child = Process.Start(start) ?? throw new InvalidOperationException("The native ABI probe did not start.");
        Task<string> error = child.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await child.WaitForExitAsync(timeout.Token);
            Assert.True(child.ExitCode == 0, $"The native ABI probe exited {child.ExitCode}. {await error}");
        }
        catch (OperationCanceledException)
        {
            if (!child.HasExited)
                child.Kill(entireProcessTree: true);
            await child.WaitForExitAsync();
            throw;
        }
    }

    public static unsafe int Main(string[] args)
    {
        if (args.Length is < 1 or > 2)
            return 2;

        switch (args[0])
        {
            case "absent":
                AssertRefused(NativeProbeStatus.LoadFailed, null);
                string rid = RuntimeInformation.RuntimeIdentifier;
                string installed = Path.Combine(AppContext.BaseDirectory, "runtimes", rid, "native", LibraryFileName("khaoz_native"));
                File.Copy(args[1], installed);
                Assert.Equal(NativeProbeStatus.LoadFailed, NativeLibraryGate.Probe().Status);
                break;
            case "host-load-failure":
                AssemblyLoadContext.Default.ResolvingUnmanagedDll += (_, name) =>
                    name == "khaoz_native" ? throw new FileLoadException() : 0;
                AssertRefused(NativeProbeStatus.LoadFailed, null);
                break;
            case "stale":
                AssertRefused(NativeProbeStatus.AbiMismatch, NativeTestAbi.Stale);
                break;
            case "missing-export":
                AssertRefused(NativeProbeStatus.MissingExport, KhaozNative.KHAOZ_NATIVE_ABI_VERSION);
                break;
            case "missing-abi":
                AssertRefused(NativeProbeStatus.MissingExport, null);
                break;
            case "diagnostics":
                NativeDiagnosticProbe.Verify();
                break;
            case "diagnostics-utf8":
                NativeDiagnosticProbe.VerifyUtf8();
                break;
            case "native-gate":
                NativeTestGateProbe.Verify(args.Length == 2 ? args[1] : null).GetAwaiter().GetResult();
                break;
            case "native-deferred-ready":
            case "native-deferred-missing":
                NativeTestGateProbe.VerifyDeferred(args[1], args[0] == "native-deferred-ready").GetAwaiter().GetResult();
                break;
            case "current":
                Assert.Equal(KhaozNative.KHAOZ_NATIVE_ABI_VERSION, KhaozNative.khaoz_native_abi_version());
                Assert.Equal(new(NativeProbeStatus.Ready, RuntimeInformation.RuntimeIdentifier,
                    KhaozNative.KHAOZ_NATIVE_ABI_VERSION, KhaozNative.KHAOZ_NATIVE_ABI_VERSION), NativeLibraryGate.Probe());
                Assert.NotEqual(nint.Zero, NativeLibraryGate.Require());
                byte initial = 1;
                Assert.Equal(0u, KhaozNative.khaoz_last_error_message((sbyte*)&initial, 1u));
                Assert.Equal(0, initial);
                break;
            default:
                return 2;
        }

        return 0;
    }

    private static void AssertRefused(NativeProbeStatus reason, uint? actualAbi)
    {
        var importFailure = Assert.Throws<NativeLibraryUnavailableException>(() => KhaozNative.khaoz_native_abi_version());
        var explicitFailure = Assert.Throws<NativeLibraryUnavailableException>(() => NativeLibraryGate.Require());
        Assert.Equal(new(reason, RuntimeInformation.RuntimeIdentifier,
            KhaozNative.KHAOZ_NATIVE_ABI_VERSION, actualAbi), NativeLibraryGate.Probe());
        AssertRefusal(importFailure, reason, actualAbi);
        AssertRefusal(explicitFailure, reason, actualAbi);
    }

    private static void AssertRefusal(NativeLibraryUnavailableException error, NativeProbeStatus reason, uint? actualAbi)
    {
        Assert.Equal(reason, error.Reason);
        Assert.Equal(RuntimeInformation.RuntimeIdentifier, error.RuntimeIdentifier);
        Assert.Equal(KhaozNative.KHAOZ_NATIVE_ABI_VERSION, error.ExpectedAbi);
        Assert.Equal(actualAbi, error.ActualAbi);
    }
}
