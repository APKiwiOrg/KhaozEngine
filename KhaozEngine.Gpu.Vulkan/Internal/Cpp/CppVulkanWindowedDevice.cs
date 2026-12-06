using System;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_gpu_reason;
using static KhaozEngine.Native.Interop.khaoz_gpu_window_kind;

namespace KhaozEngine.Gpu.Vulkan.Internal.Cpp;

internal static unsafe partial class CppVulkanWindowedDevice
{
    internal static int Open(in GpuWindowedDeviceRequest windowed, khaoz_gpu_device_diagnostic_desc startup,
        ulong* device, khaoz_gpu_refusal* refusal)
    {
        var window = windowed.Window;
        var request = new khaoz_gpu_device_windowed_desc
        {
            size = (uint)sizeof(khaoz_gpu_device_windowed_desc),
            version = KHAOZ_GPU_DESCRIPTOR_VERSION,
            width = windowed.Width,
            height = windowed.Height,
            flags = WindowFlags(windowed),
            window = new khaoz_gpu_borrowed_window_desc
            {
                size = (uint)sizeof(khaoz_gpu_borrowed_window_desc),
                version = KHAOZ_GPU_DESCRIPTOR_VERSION,
                kind = WireKind(window.Kind),
                window = (nuint)window.Handle,
                display_or_module = (nuint)DisplayOrModule(window),
            },
            startup = startup,
        };
        int status = khaoz_gpu_device_create_windowed(&request, device, refusal);
        if (status == 0) return status;
        var reason = (khaoz_gpu_reason)refusal->reason;
        if (reason == KHAOZ_GPU_REASON_WINDOW_COCOA_UNAVAILABLE)
            _ = VulkanInstanceLayout.SurfaceExtensionFor(window.Kind);
        var projected = reason switch
        {
            KHAOZ_GPU_REASON_WINDOW_KIND or KHAOZ_GPU_REASON_WINDOW_KIND_UNSUPPORTED
                => VulkanBackendCreationRefusal.WindowKindUnsupported,
            KHAOZ_GPU_REASON_WINDOW_HANDLES => VulkanBackendCreationRefusal.InvalidWindowHandles,
            KHAOZ_GPU_REASON_WINDOW_THREAD => VulkanBackendCreationRefusal.WindowOwnerThreadRequired,
            KHAOZ_GPU_REASON_WINDOW_PRESENTATION_UNAVAILABLE => VulkanBackendCreationRefusal.CandidateHeadlessOnly,
            KHAOZ_GPU_REASON_WINDOW_SURFACE_UNAVAILABLE => VulkanBackendCreationRefusal.WindowSurfaceUnavailable,
            KHAOZ_GPU_REASON_DESCRIPTOR or KHAOZ_GPU_REASON_INVALID_ARGUMENT
                => VulkanBackendCreationRefusal.InvalidWindowedOptions,
            _ => (VulkanBackendCreationRefusal?)null,
        };
        if (projected is { } typed)
            throw Refusal(typed, window.Kind, CppGpuCall.Message(nameof(IGpuBackendProvider.CreateForWindow)));
        return status;
    }

    static uint WindowFlags(in GpuWindowedDeviceRequest request)
    {
        uint flags = request.SyncToVerticalBlank ? (uint)khaoz_gpu_window_flag.KHAOZ_GPU_WINDOW_VSYNC : 0;
        if (request.Width != 0 && request.Height != 0)
            flags |= (uint)khaoz_gpu_window_flag.KHAOZ_GPU_WINDOW_DRAWABLE_AVAILABLE;
        return flags;
    }

    static uint WireKind(GpuWindowKind kind) => (uint)(kind switch
    {
        GpuWindowKind.Win32 => KHAOZ_GPU_WINDOW_WIN32,
        GpuWindowKind.X11 => KHAOZ_GPU_WINDOW_XLIB,
        GpuWindowKind.Wayland => KHAOZ_GPU_WINDOW_WAYLAND,
        GpuWindowKind.Cocoa => KHAOZ_GPU_WINDOW_COCOA,
        _ => (khaoz_gpu_window_kind)0,
    });

    static nint DisplayOrModule(GpuWindowHandle window)
    {
        if (window.Kind != GpuWindowKind.Win32 || !OperatingSystem.IsWindows() || window.Handle == 0)
            return window.Display;

        uint owner = GetWindowThreadProcessId(window.Handle, null);
        if (owner == 0)
            throw Refusal(VulkanBackendCreationRefusal.InvalidWindowHandles, window.Kind, "The HWND is unavailable.");
        if (owner != GetCurrentThreadId())
            throw Refusal(VulkanBackendCreationRefusal.WindowOwnerThreadRequired, window.Kind,
                "Create the Vulkan device on the thread that owns the HWND.");
        const int instanceIndex = -6;
        nint module = GetWindowLongPtr(window.Handle, instanceIndex);
        if (module == 0 || (window.Display != 0 && window.Display != module))
            throw Refusal(VulkanBackendCreationRefusal.InvalidWindowHandles, window.Kind,
                "The HINSTANCE must belong to the HWND.");
        return module;
    }

    static VulkanBackendCreationUnsupportedException Refusal(VulkanBackendCreationRefusal reason,
        GpuWindowKind kind, string message) => new(reason, message) { WindowKind = kind };

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint window, uint* processId);

    [LibraryImport("kernel32.dll")]
    private static partial uint GetCurrentThreadId();

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static partial nint GetWindowLongPtr(nint window, int index);
}
