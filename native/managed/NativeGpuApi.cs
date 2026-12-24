using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Native.Interop;

internal static unsafe class NativeGpuApi
{
    static readonly string[] Required =
    [
        nameof(khaoz_gpu_device_create), nameof(khaoz_gpu_device_describe), nameof(khaoz_gpu_device_describe_v2),
        nameof(khaoz_gpu_device_describe_v3), nameof(khaoz_gpu_device_describe_v4),
        nameof(khaoz_gpu_device_frame_boundary), nameof(khaoz_gpu_device_frame_boundary_with_trace),
        nameof(khaoz_gpu_device_read_counters), nameof(khaoz_gpu_device_read_loss),
        nameof(khaoz_gpu_device_read_memory),
        nameof(khaoz_gpu_device_wait), nameof(khaoz_gpu_device_drain_for_close), nameof(khaoz_gpu_device_destroy),
        nameof(khaoz_gpu_buffer_create), nameof(khaoz_gpu_buffer_update),
        nameof(khaoz_gpu_buffer_map), nameof(khaoz_gpu_buffer_unmap), nameof(khaoz_gpu_buffer_try_read),
        nameof(khaoz_gpu_commands_create), nameof(khaoz_gpu_commands_begin), nameof(khaoz_gpu_commands_end),
        nameof(khaoz_gpu_commands_update_buffer), nameof(khaoz_gpu_commands_copy_buffer),
        nameof(khaoz_gpu_submit), nameof(khaoz_gpu_fence_create), nameof(khaoz_gpu_fence_signaled),
        nameof(khaoz_gpu_fence_reset), nameof(khaoz_gpu_resource_destroy),
        nameof(khaoz_gpu_texture_create), nameof(khaoz_gpu_texture_update), nameof(khaoz_gpu_texture_try_map),
        nameof(khaoz_gpu_texture_unmap), nameof(khaoz_gpu_commands_copy_texture),
        nameof(khaoz_gpu_commands_resolve_texture),
        nameof(khaoz_gpu_commands_generate_mipmaps), nameof(khaoz_gpu_sampler_create),
        nameof(khaoz_gpu_shader_program_create), nameof(khaoz_gpu_compute_program_create),
        nameof(khaoz_gpu_graphics_program_create), nameof(khaoz_gpu_compute_pipeline_create),
        nameof(khaoz_gpu_commands_set_compute_pipeline), nameof(khaoz_gpu_commands_set_compute_resource_set),
        nameof(khaoz_gpu_commands_dispatch),
        nameof(khaoz_gpu_resource_layout_create), nameof(khaoz_gpu_resource_set_create),
        nameof(khaoz_gpu_graphics_pipeline_create),
        nameof(khaoz_gpu_framebuffer_create), nameof(khaoz_gpu_framebuffer_describe),
        nameof(khaoz_gpu_commands_require_recording),
        nameof(khaoz_gpu_commands_set_framebuffer),
        nameof(khaoz_gpu_commands_clear_color), nameof(khaoz_gpu_commands_clear_depth),
        nameof(khaoz_gpu_commands_read_attachment_clear_state),
        nameof(khaoz_gpu_commands_set_pipeline), nameof(khaoz_gpu_commands_set_graphics_resource_set),
        nameof(khaoz_gpu_commands_set_scissor), nameof(khaoz_gpu_commands_set_full_scissor),
        nameof(khaoz_gpu_commands_draw), nameof(khaoz_gpu_commands_draw_indexed),
        nameof(khaoz_gpu_commands_set_vertex_buffer), nameof(khaoz_gpu_commands_set_index_buffer),
        nameof(khaoz_gpu_device_create_v2),
        nameof(khaoz_gpu_device_create_windowed),
        nameof(khaoz_gpu_device_read_presentation),
        nameof(khaoz_gpu_device_configure_presentation),
        nameof(khaoz_gpu_commands_copy_swapchain_color),
        nameof(khaoz_gpu_timestamp_pool_create),
        nameof(khaoz_gpu_commands_timestamps),
        nameof(khaoz_gpu_timestamp_try_resolve),
        nameof(khaoz_gpu_pipeline_read_diagnostics),
        nameof(khaoz_gpu_pipeline_read_budgeted_diagnostics),
        nameof(khaoz_gpu_device_describe_diagnostics),
        nameof(khaoz_gpu_device_seed_pipeline_cache), nameof(khaoz_gpu_device_read_pipeline_cache),
        nameof(khaoz_gpu_graphics_pipeline_create_v2),
    ];

    static readonly Lazy<bool> PrelinkedImports = new(PrelinkImports);

    internal static void Require(bool prelink = false)
    {
        nint library = NativeLibraryGate.Require();
        foreach (string symbol in Required)
            if (!NativeLibrary.TryGetExport(library, symbol, out _))
                throw new NativeLibraryUnavailableException(
                    NativeLibraryGate.Probe() with { Status = NativeProbeStatus.MissingExport });

        if (prelink && RuntimeFeature.IsDynamicCodeSupported)
            _ = PrelinkedImports.Value;
    }

    static bool PrelinkImports()
    {
        Type imports = typeof(KhaozNative);
        RuntimeHelpers.RunClassConstructor(imports.TypeHandle);
        foreach (string symbol in Required)
            Marshal.Prelink(imports.GetMethod(symbol)!);
        return true;
    }

    internal static bool IsUnsupported(int status, in khaoz_gpu_refusal refusal)
        => status == (int)khaoz_status_code.KHAOZ_ERROR_UNSUPPORTED
           && refusal.reason == (uint)khaoz_gpu_reason.KHAOZ_GPU_REASON_UNSUPPORTED;

    internal static string Message(string operation)
    {
        const int capacity = 2048;
        sbyte* data = stackalloc sbyte[capacity];
        khaoz_last_error_message(data, capacity);
        return $"{operation}: {Marshal.PtrToStringUTF8((nint)data)}";
    }
}
