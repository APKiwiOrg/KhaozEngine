using System;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Gpu.Vulkan.Internal.Cpp;

internal static unsafe class CppNativeExports
{
    static readonly string[] Required =
    [
        nameof(khaoz_gpu_device_create), nameof(khaoz_gpu_device_describe), nameof(khaoz_gpu_device_describe_v2),
        nameof(khaoz_gpu_device_wait), nameof(khaoz_gpu_device_destroy),
        nameof(khaoz_gpu_buffer_create), nameof(khaoz_gpu_buffer_update),
        nameof(khaoz_gpu_buffer_map), nameof(khaoz_gpu_buffer_unmap), nameof(khaoz_gpu_buffer_try_read),
        nameof(khaoz_gpu_commands_create), nameof(khaoz_gpu_commands_begin), nameof(khaoz_gpu_commands_end),
        nameof(khaoz_gpu_commands_update_buffer), nameof(khaoz_gpu_commands_copy_buffer),
        nameof(khaoz_gpu_submit), nameof(khaoz_gpu_fence_create), nameof(khaoz_gpu_fence_signaled),
        nameof(khaoz_gpu_fence_reset), nameof(khaoz_gpu_resource_destroy),
        nameof(khaoz_gpu_texture_create), nameof(khaoz_gpu_texture_update), nameof(khaoz_gpu_texture_try_map),
        nameof(khaoz_gpu_texture_unmap), nameof(khaoz_gpu_commands_copy_texture),
        nameof(khaoz_gpu_commands_generate_mipmaps), nameof(khaoz_gpu_sampler_create),
        nameof(khaoz_gpu_shader_program_create),
        nameof(khaoz_gpu_resource_layout_create), nameof(khaoz_gpu_resource_set_create),
        nameof(khaoz_gpu_graphics_pipeline_create),
        nameof(khaoz_gpu_framebuffer_create), nameof(khaoz_gpu_commands_require_recording),
        nameof(khaoz_gpu_commands_set_framebuffer),
        nameof(khaoz_gpu_commands_clear_color), nameof(khaoz_gpu_commands_clear_depth),
        nameof(khaoz_gpu_commands_set_pipeline), nameof(khaoz_gpu_commands_set_graphics_resource_set),
        nameof(khaoz_gpu_commands_set_scissor), nameof(khaoz_gpu_commands_set_full_scissor),
        nameof(khaoz_gpu_commands_draw), nameof(khaoz_gpu_commands_draw_indexed),
        nameof(khaoz_gpu_commands_set_vertex_buffer), nameof(khaoz_gpu_commands_set_index_buffer),
    ];

    internal static void Require()
    {
        try
        {
            nint library = NativeLibraryGate.Require();
            foreach (string symbol in Required)
                if (!NativeLibrary.TryGetExport(library, symbol, out _))
                    throw new NativeLibraryUnavailableException(NativeLibraryGate.Probe() with { Status = NativeProbeStatus.MissingExport });
        }
        catch (NativeLibraryUnavailableException ex)
        {
            throw new VulkanBackendCreationUnsupportedException(VulkanBackendCreationRefusal.NativeLibraryUnavailable,
                "The native Vulkan candidate cannot load the shared native runtime.", ex)
            {
                RuntimeIdentifier = ex.RuntimeIdentifier,
                ExpectedAbi = ex.ExpectedAbi,
                ActualAbi = ex.ActualAbi,
            };
        }
    }
}
