using System;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Gpu.Vulkan.Internal;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using Xunit;
using static KhaozEngine.Native.Interop.khaoz_gpu_reason;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    [Theory, Trait("Category", "Native")]
    [InlineData(false)]
    [InlineData(true)]
    public void CandidateWireUsesHostDrawableReadiness(bool ready)
    {
        var request = new GpuWindowHostRequest(new(new(GpuWindowKind.Wayland, 1, 2), 320, 240, true), ready);
        var wire = CppVulkanWindowedDevice.BuildRequest(in request, default);
        Assert.Equal(request.Device.Width, wire.width);
        Assert.Equal(request.Device.Height, wire.height);
        Assert.Equal(ready, (wire.flags & (uint)khaoz_gpu_window_flag.KHAOZ_GPU_WINDOW_DRAWABLE_AVAILABLE) != 0);
    }

    [Theory, Trait("Category", "Native")]
    [InlineData(0)]
    [InlineData(41)]
    public unsafe void CandidateLeasesAPlatformWindowInsteadOfPreparingItsHandles(int platformWindow)
    {
        IGpuWindowHostPreparation candidate = new CppVulkanProvider(_ => 9);
        var request = new GpuWindowHostRequest(new(new(GpuWindowKind.Win32, 7), 320, 240, true),
            PlatformWindow: platformWindow);
        var host = candidate.PrepareWindow(in request);

        khaoz_gpu_borrowed_window_desc sent = default;
        ulong device;
        khaoz_gpu_refusal refusal;
        CppVulkanWindowedDevice.Open(in host, default, &device, &refusal, (wire, _, _) =>
        {
            sent = wire->window;
            return 0;
        });

        var expected = platformWindow == 0 ? (khaoz_gpu_window_kind.KHAOZ_GPU_WINDOW_WIN32, 7ul, 9ul)
            : (khaoz_gpu_window_kind.KHAOZ_GPU_WINDOW_PLATFORM, 41ul, 0ul);
        Assert.Equal(expected, ((khaoz_gpu_window_kind)sent.kind, sent.window, sent.display_or_module));
        Assert.Equal(platformWindow == 0 ? 9 : 0, host.Device.Window.Display);
    }

    [NativeTheory]
    [InlineData((uint)KHAOZ_GPU_REASON_WINDOW_PLATFORM_LEASE_UNAVAILABLE,
        VulkanBackendCreationRefusal.PlatformWindowLeaseUnavailable)]
    [InlineData((uint)KHAOZ_GPU_REASON_WINDOW_THREAD, VulkanBackendCreationRefusal.WindowOwnerThreadRequired)]
    [InlineData((uint)KHAOZ_GPU_REASON_WINDOW_HANDLES, VulkanBackendCreationRefusal.InvalidWindowHandles)]
    public unsafe void CandidatePlatformWindowRefusalNamesTheRealWindowKind(uint reason, VulkanBackendCreationRefusal expected)
    {
        IGpuWindowHostPreparation candidate = new CppVulkanProvider(createWindow: (_, _, refusal) =>
        {
            *refusal = new()
            {
                reason = reason,
                actual_kind = (uint)khaoz_gpu_window_kind.KHAOZ_GPU_WINDOW_PLATFORM,
                invalid_value = (uint)khaoz_gpu_backend.KHAOZ_GPU_BACKEND_VULKAN,
            };
            return (int)khaoz_status_code.KHAOZ_ERROR_UNSUPPORTED;
        });
        var host = new GpuWindowHostRequest(new(new(GpuWindowKind.Wayland, 7, 9), 320, 240, true), PlatformWindow: 41);
        using (VulkanTestAudit.Enter(VulkanTestPurpose.ExpectedCreationRefusal))
        {
            var failure = Assert.Throws<VulkanBackendCreationUnsupportedException>(() => candidate.CreateForPreparedWindow(in host));
            Assert.Equal(expected, failure.Reason);
            Assert.Equal(GpuWindowKind.Wayland, failure.WindowKind);
        }
    }

    [NativeTheory]
    [InlineData((uint)KHAOZ_GPU_REASON_LOADER, 2, VulkanBackendCreationRefusal.DriverMissing)]
    [InlineData((uint)KHAOZ_GPU_REASON_NO_DRIVER, 2, VulkanBackendCreationRefusal.DriverMissing)]
    [InlineData((uint)KHAOZ_GPU_REASON_NO_DEVICES, 2, VulkanBackendCreationRefusal.DriverMissing)]
    [InlineData((uint)KHAOZ_GPU_REASON_LOADER_VERSION, 2, VulkanBackendCreationRefusal.DriverTooOld)]
    [InlineData((uint)KHAOZ_GPU_REASON_LOADER_VERSION_EXPORT, 2, VulkanBackendCreationRefusal.DriverTooOld)]
    [InlineData((uint)KHAOZ_GPU_REASON_LOADER_ENTRY_POINT, 2, VulkanBackendCreationRefusal.MachineUnsupported)]
    [InlineData((uint)KHAOZ_GPU_REASON_ADAPTER, 2, VulkanBackendCreationRefusal.DriverTooOld)]
    [InlineData((uint)KHAOZ_GPU_REASON_ADAPTER, 3, VulkanBackendCreationRefusal.EligibleDeviceMissing)]
    [InlineData((uint)KHAOZ_GPU_REASON_WINDOW_ADAPTERS_REJECTED, 2, VulkanBackendCreationRefusal.DriverTooOld)]
    [InlineData((uint)KHAOZ_GPU_REASON_WINDOW_ADAPTERS_REJECTED, 3, VulkanBackendCreationRefusal.WindowAdaptersRejected)]
    public unsafe void CandidateWindowRefusalTellsAMissingDriverFromATooOldOne(uint reason, int newestMinor,
        VulkanBackendCreationRefusal expected)
    {
        var provider = new CppVulkanProvider(createWindow: (request, _, refusal) =>
        {
            var legacy = request->startup.legacy;
            var adapters = stackalloc khaoz_gpu_adapter[2];
            adapters[0] = new() { api_version = (1u << 22) | (2u << 12) };
            adapters[1] = new() { api_version = (1u << 22) | ((uint)newestMinor << 12) };
            fixed (byte* rejection = "refused\0"u8)
            {
                adapters[0].rejection = adapters[1].rejection = (sbyte*)rejection;
                legacy.select_adapter(adapters, 2, legacy.selection_context);
            }
            *refusal = new() { reason = reason };
            return (int)khaoz_status_code.KHAOZ_ERROR_UNSUPPORTED;
        });

        using var audit = VulkanTestAudit.Enter(VulkanTestPurpose.ExpectedCreationRefusal);
        var failure = Record.Exception(() => provider.CreateForWindow(new(new(GpuWindowKind.X11, 7, 9), 320, 240, true)));

        Assert.Equal(expected, CreationReason(failure));
    }

    [Theory, Trait("Category", "Native")]
    [InlineData(1u, "VK_KHR_surface")]
    [InlineData(2u, "VK_KHR_wayland_surface")]
    public void CandidateMissingWindowExtensionIdentifiesTheRequiredExtension(uint missing, string extension)
    {
        var wire = new khaoz_gpu_refusal
        {
            reason = (uint)KHAOZ_GPU_REASON_WINDOW_INSTANCE_EXTENSION,
            invalid_value = missing,
        };
        var selection = new CppAdapterSelection(default, null);
        var refusal = Assert.Throws<VulkanBackendCreationUnsupportedException>(() =>
            CppVulkanWindowedDevice.RefuseAdmission(GpuWindowKind.Wayland, in wire, selection, "Admission refused."));
        Assert.Equal(VulkanBackendCreationRefusal.WindowInstanceExtensionMissing, refusal.Reason);
        Assert.Equal(GpuWindowKind.Wayland, refusal.WindowKind);
        Assert.Equal(extension, refusal.RequiredExtension);
    }

    [Theory, Trait("Category", "Native")]
    [InlineData("vkCreateXlibSurfaceKHR")]
    [InlineData(null)]
    public unsafe void CandidateUnavailableSurfaceNamesTheCommandTheDriverLacks(string? command)
    {
        nint name = Marshal.StringToCoTaskMemUTF8(command);
        try
        {
            var wire = new khaoz_gpu_refusal
            {
                reason = (uint)KHAOZ_GPU_REASON_WINDOW_SURFACE_UNAVAILABLE,
                driver_call = (sbyte*)name,
            };
            var refusal = Assert.Throws<VulkanBackendCreationUnsupportedException>(() =>
                CppVulkanWindowedDevice.RefuseAdmission(GpuWindowKind.X11, in wire, new(default, null), "Admission refused."));
            Assert.Equal(VulkanBackendCreationRefusal.WindowSurfaceUnavailable, refusal.Reason);
            Assert.Equal(GpuWindowKind.X11, refusal.WindowKind);
            Assert.Equal(command, refusal.MissingRequirement);
        }
        finally
        {
            Marshal.FreeCoTaskMem(name);
        }
    }

    [Theory, Trait("Category", "Native")]
    [InlineData((uint)KHAOZ_GPU_REASON_WINDOW_SWAPCHAIN_EXTENSION,
        VulkanBackendCreationRefusal.WindowSwapchainExtensionMissing, "VK_KHR_swapchain")]
    [InlineData((uint)KHAOZ_GPU_REASON_WINDOW_PRESENT_QUEUE, VulkanBackendCreationRefusal.WindowPresentQueueMissing, null)]
    [InlineData((uint)KHAOZ_GPU_REASON_WINDOW_SURFACE_PROFILE, VulkanBackendCreationRefusal.WindowSurfaceProfileUnsupported, null)]
    public void CandidateRefusalIdentifiesTheWindowAdapterRule(uint reason, VulkanBackendCreationRefusal expected,
        string? extension)
    {
        var wire = new khaoz_gpu_refusal { reason = reason };
        const string key = "uuid:01000000000000000000000000000000";
        var selection = new CppAdapterSelection(default, key);
        var refusal = Assert.Throws<VulkanBackendCreationStateException>(() =>
            CppVulkanWindowedDevice.RefuseAdmission(GpuWindowKind.X11, in wire, selection, "Admission refused."));
        Assert.Equal(expected, refusal.Reason);
        Assert.Equal(GpuWindowKind.X11, refusal.WindowKind);
        Assert.Equal(key, refusal.AdapterKey);
        Assert.Equal(extension, refusal.RequiredExtension);
    }

    [NativeFact]
    public void ContextPreparesTheWin32PairOutsideTheCreationGate()
    {
        const GpuBackendKind backend = GpuBackendKind.VulkanNative;
        const nint hwnd = 1;
        var candidate = new CppVulkanProvider(window =>
        {
            Assert.False(GpuDeviceContext.LifecycleGateHeldForTests);
            Assert.Equal(hwnd, window.Handle);
            return 2;
        });
        GpuBackendProviders.TryGet(backend, out var prior);
        GpuBackendProviders.Register(backend, candidate);
        try
        {
            VulkanBackendCreationUnsupportedException refusal;
            using (VulkanTestAudit.Enter(VulkanTestPurpose.ExpectedCreationRefusal))
                refusal = Assert.Throws<VulkanBackendCreationUnsupportedException>(() =>
                    GpuDeviceContext.CreateForWindow(new(GpuWindowKind.Win32, hwnd), 320, 240, true, backend));
            Assert.Equal(GpuWindowKind.Win32, refusal.WindowKind);
            Assert.Equal(OperatingSystem.IsWindows() ? VulkanBackendCreationRefusal.InvalidWindowHandles
                : VulkanBackendCreationRefusal.WindowKindUnsupported, refusal.Reason);
        }
        finally
        {
            if (prior is null) GpuBackendProviders.Unregister(backend);
            else GpuBackendProviders.Register(backend, prior);
        }
    }

    [NativeFact]
    public void CandidateWindowedRefusalIdentifiesTheCocoaRouteAndMalformedPair()
    {
        var provider = new CppVulkanProvider();
        var request = new GpuWindowedDeviceRequest(new(GpuWindowKind.Cocoa, 1), 320, 240, true);
        VulkanBackendCreationUnsupportedException cocoa, pair;
        using (VulkanTestAudit.Enter(VulkanTestPurpose.ExpectedCreationRefusal))
            cocoa = Assert.Throws<VulkanBackendCreationUnsupportedException>(() => provider.CreateForWindow(request));
        Assert.Equal(VulkanBackendCreationRefusal.CocoaSurfaceUnsupported, cocoa.Reason);
        Assert.Equal(GpuWindowKind.Cocoa, cocoa.WindowKind);
        Assert.Equal("MoltenVK", cocoa.RequiredTranslationLayer);
        Assert.Equal("VK_EXT_metal_surface", cocoa.RequiredExtension);

        var invalid = request with { Window = new(GpuWindowKind.Cocoa, 1, 2) };
        using (VulkanTestAudit.Enter(VulkanTestPurpose.ExpectedCreationRefusal))
            pair = Assert.Throws<VulkanBackendCreationUnsupportedException>(() => provider.CreateForWindow(invalid));
        Assert.Equal(VulkanBackendCreationRefusal.InvalidWindowHandles, pair.Reason);
        Assert.Equal(GpuWindowKind.Cocoa, pair.WindowKind);
    }
}
