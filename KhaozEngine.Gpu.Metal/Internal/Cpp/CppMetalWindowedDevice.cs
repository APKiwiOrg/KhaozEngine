using System;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Gpu.Metal.MetalBackendCreationRefusal;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_gpu_reason;
using static KhaozEngine.Native.Interop.khaoz_gpu_window_flag;

namespace KhaozEngine.Gpu.Metal.Internal.Cpp;

internal static unsafe class CppMetalWindowedDevice
{
    const string Operation = nameof(IGpuBackendProvider.CreateForWindow);

    internal delegate int NativeCreate(khaoz_gpu_device_windowed_desc* request, ulong* device, khaoz_gpu_refusal* refusal);

    internal static GpuWindowHostRequest Prepare(in GpuWindowHostRequest host)
    {
        var window = host.Device.Window;
        if (!OperatingSystem.IsMacOS())
            throw Unsupported(CandidateHeadlessOnly, window.Kind, "The native Metal backend creates windowed devices only on macOS.");
        if (window.Kind != GpuWindowKind.Cocoa)
            throw new MetalBackendCreationArgumentException(WindowKindUnsupported, "Metal requires a Cocoa window.", "kind")
            {
                ActualWindowKind = window.Kind,
                RequiredWindowKind = GpuWindowKind.Cocoa,
                Operation = Operation,
            };
        if (host.PlatformWindow != 0) return host;
        if (window.Handle == 0)
            throw WindowArgument(WindowHandleMissing, "The Cocoa window handle is missing.");
        if (window.Display != 0)
            throw WindowArgument(InvalidWindowHandles, "Cocoa requires a zero display handle.");
        return host;
    }

    internal static GpuProviderDevice Open(in GpuWindowHostRequest host, bool observeIdentity = false)
        => Open(in host, khaoz_gpu_device_create_windowed, observeIdentity);

    internal static GpuProviderDevice OpenFixture(in GpuWindowHostRequest host, NativeCreate create)
        => Open(Prepare(in host), create);

    static GpuProviderDevice Open(in GpuWindowHostRequest host, NativeCreate create, bool observeIdentity = false)
    {
        CppMetalCreationRefusal.RequireNativeLibrary(Operation, host.Device.Window.Kind);
        int framesInFlight = CppMetalStartup.ReportRequest(CppMetalProvider.DeviceLog, presenting: true);
        var request = BuildRequest(in host, framesInFlight);
        using var observation = CppMetalIdentity.Observe(ref request.startup.legacy,
            observeIdentity || CppMetalStartup.ReadsDeviceClass);
        ulong token;
        khaoz_gpu_refusal refusal;
        int status = create(&request, &token, &refusal);
        if (status != 0)
            throw ProjectRefusal(in refusal, NativeGpuApi.Message(Operation), status);

        try
        {
            var device = new CppMetalWindowDevice(token) { ObservedIdentity = observation.Identity };
            device.InitializePresentation();
            CppMetalStartup.ReportOpened(CppMetalProvider.DeviceLog, framesInFlight, device.ObservedIdentity.DeviceClass);
            return new(device, null, null);
        }
        catch
        {
            if (token != 0)
                khaoz_gpu_device_destroy(token, &refusal);
            throw;
        }
    }

    internal static khaoz_gpu_device_windowed_desc BuildRequest(in GpuWindowHostRequest host,
        int framesInFlight = MetalFramesInFlight.Default)
    {
        var device = host.Device;
        bool platform = host.PlatformWindow != 0;
        uint flags = device.SyncToVerticalBlank ? (uint)KHAOZ_GPU_WINDOW_VSYNC : 0;
        if (host.DrawableAvailable)
            flags |= (uint)KHAOZ_GPU_WINDOW_DRAWABLE_AVAILABLE;

        return new()
        {
            size = (uint)sizeof(khaoz_gpu_device_windowed_desc),
            version = KHAOZ_GPU_DESCRIPTOR_VERSION,
            width = device.Width,
            height = device.Height,
            flags = flags,
            window = new()
            {
                size = (uint)sizeof(khaoz_gpu_borrowed_window_desc),
                version = KHAOZ_GPU_DESCRIPTOR_VERSION,
                kind = (uint)(platform ? khaoz_gpu_window_kind.KHAOZ_GPU_WINDOW_PLATFORM
                    : khaoz_gpu_window_kind.KHAOZ_GPU_WINDOW_COCOA),
                window = (nuint)(platform ? host.PlatformWindow : device.Window.Handle),
            },
            startup = new()
            {
                size = (uint)sizeof(khaoz_gpu_device_diagnostic_desc),
                version = KHAOZ_GPU_DESCRIPTOR_VERSION,
                legacy = new()
                {
                    size = (uint)sizeof(khaoz_gpu_device_desc),
                    version = KHAOZ_GPU_DESCRIPTOR_VERSION,
                },
                backend = (uint)khaoz_gpu_backend.KHAOZ_GPU_BACKEND_METAL,
                frames_in_flight = (uint)framesInFlight,
            },
        };
    }

    internal static Exception ProjectRefusal(in khaoz_gpu_refusal refusal, string message,
        int status = (int)khaoz_status_code.KHAOZ_ERROR_UNSUPPORTED)
    {
        const GpuWindowKind kind = GpuWindowKind.Cocoa;
        return (khaoz_gpu_reason)refusal.reason switch
        {
            KHAOZ_GPU_REASON_WINDOW_PRESENTATION_UNAVAILABLE => Unsupported(CandidateHeadlessOnly, kind, message),
            KHAOZ_GPU_REASON_WINDOW_PLATFORM_LEASE_UNAVAILABLE => Unsupported(PlatformWindowLeaseUnavailable, kind, message),
            KHAOZ_GPU_REASON_WINDOW_KIND or KHAOZ_GPU_REASON_WINDOW_KIND_UNSUPPORTED =>
                new MetalBackendCreationArgumentException(WindowKindUnsupported, message, "kind")
                {
                    ActualWindowKind = WindowKind(refusal.actual_kind),
                    RequiredWindowKind = kind,
                    Operation = Operation,
                },
            KHAOZ_GPU_REASON_WINDOW_THREAD => WindowArgument(WindowOwnerThreadRequired, message),
            KHAOZ_GPU_REASON_WINDOW_HANDLES => WindowArgument(InvalidWindowHandles, message),
            KHAOZ_GPU_REASON_WINDOW_COCOA_VIEW_MISSING => WindowArgument(ContentViewMissing, message,
                Marshal.PtrToStringUTF8((nint)refusal.driver_call)),
            KHAOZ_GPU_REASON_WINDOW_COCOA_LAYER_UNAVAILABLE => new MetalBackendCreationStateException(NativeLayerUnavailable, message)
            {
                WindowKind = kind,
                NativeClass = "CAMetalLayer",
                Operation = Operation,
                NativeOperation = Marshal.PtrToStringUTF8((nint)refusal.driver_call),
            },
            KHAOZ_GPU_REASON_WINDOW_COCOA_PRESENTATION_IN_USE =>
                new MetalBackendCreationStateException(PresentationTargetInUse, message)
                {
                    WindowKind = kind,
                    Operation = Operation,
                },
            KHAOZ_GPU_REASON_WINDOW_COCOA_UNAVAILABLE => Unsupported(CandidateUnavailable, kind, message),
            KHAOZ_GPU_REASON_DESCRIPTOR or KHAOZ_GPU_REASON_INVALID_ARGUMENT =>
                new MetalBackendCreationArgumentException(InvalidWindowedOptions, message, "request")
                {
                    WindowKind = kind,
                    Operation = Operation,
                },
            _ => CppMetalCreationRefusal.Project(status, in refusal, message, Operation, kind),
        };
    }

    static GpuWindowKind? WindowKind(uint kind) => (khaoz_gpu_window_kind)kind switch
    {
        khaoz_gpu_window_kind.KHAOZ_GPU_WINDOW_WIN32 => GpuWindowKind.Win32,
        khaoz_gpu_window_kind.KHAOZ_GPU_WINDOW_XLIB => GpuWindowKind.X11,
        khaoz_gpu_window_kind.KHAOZ_GPU_WINDOW_WAYLAND => GpuWindowKind.Wayland,
        khaoz_gpu_window_kind.KHAOZ_GPU_WINDOW_COCOA => GpuWindowKind.Cocoa,
        _ => null,
    };

    static MetalBackendCreationArgumentException WindowArgument(MetalBackendCreationRefusal reason, string message,
        string? nativeOperation = null) => new(reason, message, "window")
        {
            WindowKind = GpuWindowKind.Cocoa,
            Operation = Operation,
            NativeOperation = nativeOperation,
        };

    static MetalBackendCreationUnsupportedException Unsupported(MetalBackendCreationRefusal reason, GpuWindowKind kind,
        string message) => new(reason, message)
        {
            WindowKind = kind,
            Backend = GpuBackendKind.MetalNative,
            Operation = Operation,
        };
}
