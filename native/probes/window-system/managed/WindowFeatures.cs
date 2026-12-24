using KhaozEngine.Gpu.Vulkan.Internal;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.khaoz_gpu_window_device_feature;
using static KhaozEngine.Native.Interop.khaoz_gpu_window_instance_feature;

namespace KhaozEngine.Probes.VulkanWindow;

static class WindowFeatures
{
    internal static VulkanWindowInstanceFeatures ReadInstance(khaoz_gpu_presentation_snapshot_v2 snapshot)
    {
        var flags = (khaoz_gpu_window_instance_feature)snapshot.instance_features;
        string? platform = (flags & (KHAOZ_GPU_WINDOW_INSTANCE_WIN32 | KHAOZ_GPU_WINDOW_INSTANCE_XLIB
            | KHAOZ_GPU_WINDOW_INSTANCE_WAYLAND)) switch
        {
            KHAOZ_GPU_WINDOW_INSTANCE_WIN32 => "VK_KHR_win32_surface",
            KHAOZ_GPU_WINDOW_INSTANCE_XLIB => "VK_KHR_xlib_surface",
            KHAOZ_GPU_WINDOW_INSTANCE_WAYLAND => "VK_KHR_wayland_surface",
            _ => null,
        };
        return new(snapshot.instance_api_version, (flags & KHAOZ_GPU_WINDOW_INSTANCE_SURFACE) != 0, platform,
            (flags & KHAOZ_GPU_WINDOW_INSTANCE_SYNC_VALIDATION) != 0);
    }

    internal static VulkanWindowDeviceFeatures ReadDevice(khaoz_gpu_presentation_snapshot_v2 snapshot)
    {
        var flags = (khaoz_gpu_window_device_feature)snapshot.device_features;
        string? presentFence = (flags & (KHAOZ_GPU_WINDOW_DEVICE_KHR_PRESENT_FENCE
            | KHAOZ_GPU_WINDOW_DEVICE_EXT_PRESENT_FENCE)) switch
        {
            KHAOZ_GPU_WINDOW_DEVICE_KHR_PRESENT_FENCE => "VK_KHR_swapchain_maintenance1",
            KHAOZ_GPU_WINDOW_DEVICE_EXT_PRESENT_FENCE => "VK_EXT_swapchain_maintenance1",
            _ => null,
        };
        return new((flags & KHAOZ_GPU_WINDOW_DEVICE_SWAPCHAIN) != 0,
            (flags & KHAOZ_GPU_WINDOW_DEVICE_DYNAMIC_RENDERING) != 0,
            (flags & KHAOZ_GPU_WINDOW_DEVICE_SYNCHRONIZATION_2) != 0,
            (flags & KHAOZ_GPU_WINDOW_DEVICE_TIMELINE_SEMAPHORE) != 0, presentFence,
            (flags & KHAOZ_GPU_WINDOW_DEVICE_PRESENT_QUEUE_IDLE) != 0);
    }
}
