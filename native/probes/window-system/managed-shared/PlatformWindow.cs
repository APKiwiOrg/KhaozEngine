using System;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;
using KhaozEngine.Windowing;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Probes.WindowSystem;

/// <summary>Reads and drives the engine's SDL window through its platform token.</summary>
static unsafe class PlatformWindow
{
    internal static string Host(AppWindow window) => window.NativeWindowForTests == 0 ? "silk" : "sdl";

    internal static string Route(AppWindow window)
    {
        nint token = window.NativeWindowForTests;
        if (token == 0) return "borrowed-handles";

        // The lease refuses first. The backend is one that cannot take this window, so a free one opens no driver.
        var backend = window.WindowHandleKind == GpuWindowKind.Cocoa
            ? khaoz_gpu_backend.KHAOZ_GPU_BACKEND_VULKAN : khaoz_gpu_backend.KHAOZ_GPU_BACKEND_METAL;
        var request = new khaoz_gpu_device_windowed_desc
        {
            size = (uint)sizeof(khaoz_gpu_device_windowed_desc),
            version = KHAOZ_GPU_DESCRIPTOR_VERSION,
            flags = (uint)khaoz_gpu_window_flag.KHAOZ_GPU_WINDOW_ADMISSION_ONLY,
            window = new khaoz_gpu_borrowed_window_desc
            {
                size = (uint)sizeof(khaoz_gpu_borrowed_window_desc),
                version = KHAOZ_GPU_DESCRIPTOR_VERSION,
                kind = (uint)khaoz_gpu_window_kind.KHAOZ_GPU_WINDOW_PLATFORM,
                window = (nuint)token,
            },
            startup = new khaoz_gpu_device_diagnostic_desc
            {
                size = (uint)sizeof(khaoz_gpu_device_diagnostic_desc),
                version = KHAOZ_GPU_DESCRIPTOR_VERSION,
                backend = (uint)backend,
                legacy = new khaoz_gpu_device_desc
                {
                    size = (uint)sizeof(khaoz_gpu_device_desc),
                    version = KHAOZ_GPU_DESCRIPTOR_VERSION,
                },
            },
        };
        ulong device;
        khaoz_gpu_refusal refusal;
        khaoz_gpu_device_create_windowed(&request, &device, &refusal);
        return (khaoz_gpu_reason)refusal.reason switch
        {
            khaoz_gpu_reason.KHAOZ_GPU_REASON_WINDOW_PLATFORM_LEASE_UNAVAILABLE => "platform-window",
            khaoz_gpu_reason.KHAOZ_GPU_REASON_WINDOW_KIND_UNSUPPORTED or
                khaoz_gpu_reason.KHAOZ_GPU_REASON_WINDOW_COCOA_UNAVAILABLE => "borrowed-handles",
            var reason => throw new InvalidOperationException($"The window lease answered with {reason}."),
        };
    }

    internal static bool IsGone(nint token)
    {
        khaoz_platform_metrics metrics;
        khaoz_platform_result result;
        khaoz_platform_window_metrics((khaoz_platform_window*)token, &metrics, &result);
        return (khaoz_platform_reason)result.reason == khaoz_platform_reason.KHAOZ_PLATFORM_REASON_STALE_HANDLE;
    }

    internal static void SetIconified(AppWindow window, bool iconified)
    {
        var token = (khaoz_platform_window*)window.NativeWindowForTests;
        if (token == null)
        {
            window.SetSilkIconified(iconified);
            return;
        }
        khaoz_platform_result result;
        int status = iconified ? khaoz_platform_window_minimize(token, &result) : khaoz_platform_window_restore(token, &result);
        if (status != (int)khaoz_status_code.KHAOZ_OK)
            throw new InvalidOperationException($"The window refused to {(iconified ? "minimize" : "restore")}.");
    }
}
