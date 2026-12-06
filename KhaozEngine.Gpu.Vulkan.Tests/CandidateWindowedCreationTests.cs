using System;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    [Theory]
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
            var refusal = Assert.Throws<VulkanBackendCreationUnsupportedException>(() =>
                GpuDeviceContext.CreateForWindow(new(GpuWindowKind.Win32, hwnd), 320, 240, true, backend));
            Assert.Equal(GpuWindowKind.Win32, refusal.WindowKind);
            Assert.Equal(OperatingSystem.IsWindows() ? VulkanBackendCreationRefusal.CandidateHeadlessOnly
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
        var provider = KhaozEngineVulkan.CreateCandidate();
        var request = new GpuWindowedDeviceRequest(new(GpuWindowKind.Cocoa, 1), 320, 240, true);
        var cocoa = Assert.Throws<VulkanBackendCreationUnsupportedException>(() => provider.CreateForWindow(request));
        Assert.Equal(VulkanBackendCreationRefusal.CocoaSurfaceUnsupported, cocoa.Reason);
        Assert.Equal(GpuWindowKind.Cocoa, cocoa.WindowKind);
        Assert.Equal("MoltenVK", cocoa.RequiredTranslationLayer);
        Assert.Equal("VK_EXT_metal_surface", cocoa.RequiredExtension);

        var invalid = request with { Window = new(GpuWindowKind.Cocoa, 1, 2) };
        var pair = Assert.Throws<VulkanBackendCreationUnsupportedException>(() => provider.CreateForWindow(invalid));
        Assert.Equal(VulkanBackendCreationRefusal.InvalidWindowHandles, pair.Reason);
        Assert.Equal(GpuWindowKind.Cocoa, pair.WindowKind);
    }
}
