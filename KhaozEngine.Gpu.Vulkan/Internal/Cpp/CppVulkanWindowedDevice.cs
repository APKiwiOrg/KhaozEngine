using System;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_gpu_reason;
using static KhaozEngine.Native.Interop.khaoz_gpu_window_kind;

namespace KhaozEngine.Gpu.Vulkan.Internal.Cpp;

internal static unsafe partial class CppVulkanWindowedDevice
{
    internal delegate int NativeCreate(khaoz_gpu_device_windowed_desc* request, ulong* device, khaoz_gpu_refusal* refusal);

    internal static int Open(in GpuWindowHostRequest host, khaoz_gpu_device_diagnostic_desc startup,
        bool admissionOnly, ulong* device, khaoz_gpu_refusal* refusal, NativeCreate? create)
    {
        var request = BuildRequest(in host, startup);
        if (admissionOnly)
            request.flags |= (uint)khaoz_gpu_window_flag.KHAOZ_GPU_WINDOW_ADMISSION_ONLY;
        return create is null ? khaoz_gpu_device_create_windowed(&request, device, refusal) : create(&request, device, refusal);
    }

    internal static void RefuseAdmission(GpuWindowKind kind, in khaoz_gpu_refusal refusal,
        CppAdapterSelection selection, string message)
    {
        var reason = (khaoz_gpu_reason)refusal.reason;
        if (reason == KHAOZ_GPU_REASON_WINDOW_COCOA_UNAVAILABLE)
            _ = VulkanInstanceLayout.SurfaceExtensionFor(kind);
        var adapterReason = WindowAdapterReason(reason);
        if (adapterReason is { } adapter)
            selection.RefuseWindowAdapter(adapter, kind, message);
        if (reason == KHAOZ_GPU_REASON_WINDOW_INSTANCE_EXTENSION)
            throw new VulkanBackendCreationUnsupportedException(VulkanBackendCreationRefusal.WindowInstanceExtensionMissing,
                message)
            {
                WindowKind = kind,
                RequiredExtension = refusal.invalid_value == 1 ? "VK_KHR_surface"
                    : VulkanInstanceLayout.SurfaceExtensionFor(kind),
            };
        var projected = reason switch
        {
            KHAOZ_GPU_REASON_WINDOW_KIND or KHAOZ_GPU_REASON_WINDOW_KIND_UNSUPPORTED
                => VulkanBackendCreationRefusal.WindowKindUnsupported,
            KHAOZ_GPU_REASON_WINDOW_HANDLES => VulkanBackendCreationRefusal.InvalidWindowHandles,
            KHAOZ_GPU_REASON_WINDOW_THREAD => VulkanBackendCreationRefusal.WindowOwnerThreadRequired,
            KHAOZ_GPU_REASON_WINDOW_PLATFORM_LEASE_UNAVAILABLE => VulkanBackendCreationRefusal.PlatformWindowLeaseUnavailable,
            KHAOZ_GPU_REASON_WINDOW_PRESENTATION_UNAVAILABLE => VulkanBackendCreationRefusal.CandidateHeadlessOnly,
            KHAOZ_GPU_REASON_WINDOW_SURFACE_UNAVAILABLE => VulkanBackendCreationRefusal.WindowSurfaceUnavailable,
            KHAOZ_GPU_REASON_DESCRIPTOR or KHAOZ_GPU_REASON_INVALID_ARGUMENT
                => VulkanBackendCreationRefusal.InvalidWindowedOptions,
            _ => (VulkanBackendCreationRefusal?)null,
        };
        if (projected is { } typed)
            throw Refusal(typed, kind, message);
    }

    internal static VulkanBackendCreationRefusal? WindowAdapterReason(khaoz_gpu_reason reason) => reason switch
    {
        KHAOZ_GPU_REASON_WINDOW_SWAPCHAIN_EXTENSION => VulkanBackendCreationRefusal.WindowSwapchainExtensionMissing,
        KHAOZ_GPU_REASON_WINDOW_PRESENT_QUEUE => VulkanBackendCreationRefusal.WindowPresentQueueMissing,
        KHAOZ_GPU_REASON_WINDOW_SURFACE_PROFILE => VulkanBackendCreationRefusal.WindowSurfaceProfileUnsupported,
        KHAOZ_GPU_REASON_WINDOW_PRESENT_COMPLETION => VulkanBackendCreationRefusal.WindowPresentCompletionUnavailable,
        KHAOZ_GPU_REASON_WINDOW_ADAPTERS_REJECTED => VulkanBackendCreationRefusal.WindowAdaptersRejected,
        KHAOZ_GPU_REASON_WINDOW_SELECTION_DECLINED => VulkanBackendCreationRefusal.WindowAdapterSelectionDeclined,
        _ => null,
    };

    internal static VulkanBackendCreationUnsupportedException PresentationUnavailable(GpuWindowKind kind)
        => Refusal(VulkanBackendCreationRefusal.CandidateHeadlessOnly, kind,
            "The Vulkan candidate does not provide a swapchain for the admitted window.");

    internal static khaoz_gpu_device_windowed_desc BuildRequest(in GpuWindowHostRequest host,
        khaoz_gpu_device_diagnostic_desc startup)
    {
        var window = host.Device.Window;
        bool platform = host.PlatformWindow != 0;
        return new khaoz_gpu_device_windowed_desc
        {
            size = (uint)sizeof(khaoz_gpu_device_windowed_desc),
            version = KHAOZ_GPU_DESCRIPTOR_VERSION,
            width = host.Device.Width,
            height = host.Device.Height,
            flags = WindowFlags(host),
            window = new khaoz_gpu_borrowed_window_desc
            {
                size = (uint)sizeof(khaoz_gpu_borrowed_window_desc),
                version = KHAOZ_GPU_DESCRIPTOR_VERSION,
                kind = platform ? (uint)KHAOZ_GPU_WINDOW_PLATFORM : WireKind(window.Kind),
                window = (nuint)(platform ? host.PlatformWindow : window.Handle),
                display_or_module = platform ? 0 : (nuint)window.Display,
            },
            startup = startup,
        };
    }

    static uint WindowFlags(in GpuWindowHostRequest host)
    {
        uint flags = host.Device.SyncToVerticalBlank ? (uint)khaoz_gpu_window_flag.KHAOZ_GPU_WINDOW_VSYNC : 0;
        if (host.DrawableAvailable)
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

    internal static nint ResolveWin32Module(GpuWindowHandle window)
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
