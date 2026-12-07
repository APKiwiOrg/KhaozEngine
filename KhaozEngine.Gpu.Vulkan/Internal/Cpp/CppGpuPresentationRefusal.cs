using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.khaoz_gpu_reason;
using static KhaozEngine.Native.Interop.khaoz_gpu_window_kind;

namespace KhaozEngine.Gpu.Vulkan.Internal.Cpp;

internal static class CppGpuPresentationRefusal
{
    internal static VulkanPresentationException Translate(in khaoz_gpu_refusal refusal, string command, string message)
    {
        var reason = (khaoz_gpu_reason)refusal.reason;
        return new(reason switch
        {
            KHAOZ_GPU_REASON_WINDOW_FRAME_UNAVAILABLE => VulkanPresentationRefusal.FrameUnavailable,
            KHAOZ_GPU_REASON_WINDOW_FRAME_STALE => VulkanPresentationRefusal.StaleFrame,
            KHAOZ_GPU_REASON_WINDOW_FRAMEBUFFER_OWNED => VulkanPresentationRefusal.DeviceOwnedFramebuffer,
            KHAOZ_GPU_REASON_WINDOW_QUEUE_BUSY => VulkanPresentationRefusal.WindowCallInProgress,
            _ => VulkanPresentationRefusal.WindowOwnerThreadRequired,
        }, message)
        {
            Command = command,
            SubjectHandle = refusal.subject != 0 ? refusal.subject : null,
            RecordedSequence = reason == KHAOZ_GPU_REASON_WINDOW_FRAME_STALE ? refusal.dynamic_offset.ring_base : null,
            CurrentSequence = reason == KHAOZ_GPU_REASON_WINDOW_FRAME_STALE ? refusal.limit : null,
            WindowKind = reason == KHAOZ_GPU_REASON_WINDOW_THREAD ? WindowKind(refusal.actual_kind) : null,
        };
    }

    internal static GpuWindowKind? WindowKind(uint kind) => (khaoz_gpu_window_kind)kind switch
    {
        KHAOZ_GPU_WINDOW_WIN32 => GpuWindowKind.Win32,
        KHAOZ_GPU_WINDOW_XLIB => GpuWindowKind.X11,
        KHAOZ_GPU_WINDOW_WAYLAND => GpuWindowKind.Wayland,
        _ => null,
    };
}
