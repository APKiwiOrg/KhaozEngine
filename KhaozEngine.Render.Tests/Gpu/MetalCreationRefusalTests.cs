using System;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.D3D11.Internal;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Gpu.Metal;
using KhaozEngine.Gpu.Metal.Internal;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using KhaozEngine.Native.Interop;
using Xunit;
using static KhaozEngine.Native.Interop.khaoz_gpu_reason;

namespace KhaozEngine.Tests.Gpu;

public sealed class MetalCreationRefusalTests
{
    [Theory]
    [InlineData(GpuWindowKind.Win32, false, MetalBackendCreationRefusal.WindowKindUnsupported)]
    [InlineData(GpuWindowKind.Cocoa, true, MetalBackendCreationRefusal.WindowHandleMissing)]
    public void WindowAdmissionDistinguishesKindAndHandle(GpuWindowKind kind, bool nil, MetalBackendCreationRefusal reason)
    {
        var refusal = Assert.Throws<MetalBackendCreationArgumentException>(() =>
            MetalLayerHost.RequireWindowForTests(kind, nil ? IntPtr.Zero : new IntPtr(1)));
        Assert.Equal(reason, refusal.Reason);
        Assert.IsAssignableFrom<ArgumentException>(refusal);
        if (reason == MetalBackendCreationRefusal.WindowKindUnsupported)
        {
            Assert.Equal(kind, refusal.ActualWindowKind);
            Assert.Equal(GpuWindowKind.Cocoa, refusal.RequiredWindowKind);
            Assert.Equal("kind", refusal.ParamName);
        }
        else
        {
            Assert.Equal(GpuWindowKind.Cocoa, refusal.WindowKind);
            Assert.Equal("window", refusal.ParamName);
        }
        MetalLayerHost.RequireWindowForTests(GpuWindowKind.Cocoa, new IntPtr(1));
    }

    [Fact]
    public void NativeSurfaceFaultsCarryTheirContext()
    {
        var view = Assert.Throws<MetalBackendCreationArgumentException>(() => MetalLayerHost.RequireContentViewForTests(false));
        Assert.Equal(MetalBackendCreationRefusal.ContentViewMissing, view.Reason);
        Assert.Equal(GpuWindowKind.Cocoa, view.WindowKind);
        Assert.Equal("window", view.ParamName);
        MetalLayerHost.RequireContentViewForTests(true);
        var layer = Assert.Throws<MetalBackendCreationStateException>(() => MetalLayerHost.RequireNativeLayerForTests(false, "class absent"));
        Assert.Equal(MetalBackendCreationRefusal.NativeLayerUnavailable, layer.Reason);
        Assert.Equal("class absent", layer.Detail);
        Assert.Equal("CAMetalLayer", layer.NativeClass);
        Assert.IsAssignableFrom<InvalidOperationException>(layer);
        MetalLayerHost.RequireNativeLayerForTests(true, "");
    }

    [Fact]
    public void ProviderFaultsCarrySettingsMachineAndPlatform()
    {
        var foreign = new D3D11BackendProvider(environment: _ => null).ResolveHeadlessSettings(new(false, false));
        using var device = new FakeGpuDevice(GpuBackendKind.MetalNative);
        var provider = new MetalBackendProvider(environment: _ => null, headless: _ => new(device, null, null));
        var settings = Assert.Throws<GpuBackendCreationArgumentException>(() => provider.CreateHeadless(foreign));
        Assert.Equal(GpuBackendCreationRefusal.ForeignDiagnosticSettings, settings.Reason);
        Assert.Equal(foreign.GetType(), settings.ActualType);
        Assert.Equal("settings", settings.ParamName);
        Assert.Equal(GpuBackendKind.MetalNative, settings.ExpectedBackend);
        Assert.IsAssignableFrom<ArgumentException>(settings);
        provider.CreateHeadless(provider.ResolveHeadlessSettings(new(false, false)));
        var machine = Assert.Throws<MetalBackendCreationUnsupportedException>(() => MetalBackendProvider.RequireMachineSupportForTests("family below floor"));
        MetalBackendProvider.RequireMachineSupportForTests(null);
        Assert.Equal(MetalBackendCreationRefusal.MachineUnsupported, machine.Reason);
        Assert.Equal("family below floor", machine.MissingRequirement);
        Assert.Equal(GpuBackendKind.MetalNative, machine.Backend);
        Assert.IsAssignableFrom<NotSupportedException>(machine);
        var platform = MetalBackendProvider.PlatformRefusalForTests("headless");
        Assert.Equal(MetalBackendCreationRefusal.OperatingSystemUnsupported, platform.Reason);
        Assert.Equal("headless", platform.CreationPath);
        Assert.Equal("macOS", platform.RequiredOperatingSystem);
        Assert.IsAssignableFrom<PlatformNotSupportedException>(platform);
        var resource = MetalResourceFactory.PlatformRefusalForTests("A GPU buffer");
        Assert.Equal(MetalBackendCreationRefusal.NativeResourceUnavailableOnPlatform, resource.Reason);
        Assert.Equal("A GPU buffer", resource.ResourceKind);
        Assert.Equal("macOS", resource.RequiredOperatingSystem);
    }

    [Fact]
    public void CandidatePreparationKeepsPlatformWindowsOffTheBorrowedRoute()
    {
        IGpuBackendProvider provider = new CppMetalProvider();
        var valid = new GpuWindowHostRequest(new(new(GpuWindowKind.Cocoa, 1), 320, 240, false));
        if (!OperatingSystem.IsMacOS())
        {
            var platform = Assert.Throws<MetalBackendCreationUnsupportedException>(() => provider.CreateForWindow(valid.Device));
            Assert.Equal(MetalBackendCreationRefusal.CandidateHeadlessOnly, platform.Reason);
            Assert.Equal(GpuWindowKind.Cocoa, platform.WindowKind);
            return;
        }

        var preparation = Assert.IsAssignableFrom<IGpuWindowHostPreparation>(provider);
        Assert.Equal(valid, preparation.PrepareWindow(valid));
        var platformOwned = valid with { PlatformOwned = true };
        var failure = Assert.Throws<MetalBackendCreationUnsupportedException>(() => preparation.PrepareWindow(platformOwned));
        Assert.Equal(MetalBackendCreationRefusal.PlatformWindowLeaseUnavailable, failure.Reason);
        Assert.Equal(GpuWindowKind.Cocoa, failure.WindowKind);
    }

    [Theory]
    [InlineData((uint)KHAOZ_GPU_REASON_WINDOW_THREAD, MetalBackendCreationRefusal.WindowOwnerThreadRequired)]
    [InlineData((uint)KHAOZ_GPU_REASON_WINDOW_HANDLES, MetalBackendCreationRefusal.InvalidWindowHandles)]
    [InlineData((uint)KHAOZ_GPU_REASON_WINDOW_COCOA_VIEW_MISSING, MetalBackendCreationRefusal.ContentViewMissing)]
    public void CandidateProjectsTypedCocoaArgumentRefusals(uint nativeReason, MetalBackendCreationRefusal expected)
    {
        var native = new khaoz_gpu_refusal { reason = nativeReason };
        var failure = Assert.IsType<MetalBackendCreationArgumentException>(
            CppMetalWindowedDevice.ProjectRefusal(in native, "Cocoa argument refused."));
        Assert.Equal(expected, failure.Reason);
        Assert.Equal(GpuWindowKind.Cocoa, failure.WindowKind);
        Assert.Equal(nameof(IGpuBackendProvider.CreateForWindow), failure.Operation);
    }

    [Theory]
    [InlineData((uint)KHAOZ_GPU_REASON_WINDOW_COCOA_LAYER_UNAVAILABLE, MetalBackendCreationRefusal.NativeLayerUnavailable)]
    [InlineData((uint)KHAOZ_GPU_REASON_WINDOW_COCOA_PRESENTATION_IN_USE, MetalBackendCreationRefusal.PresentationTargetInUse)]
    public unsafe void CandidateDistinguishesLayerRefusalFromProvisionalPresentation(uint nativeReason,
        MetalBackendCreationRefusal expected)
    {
        var native = new khaoz_gpu_refusal { reason = (uint)KHAOZ_GPU_REASON_WINDOW_PRESENTATION_UNAVAILABLE };
        var provision = Assert.IsType<MetalBackendCreationUnsupportedException>(
            CppMetalWindowedDevice.ProjectRefusal(in native, "Cocoa presentation deferred."));
        Assert.Equal(MetalBackendCreationRefusal.CandidateHeadlessOnly, provision.Reason);
        Assert.Equal(GpuWindowKind.Cocoa, provision.WindowKind);
        Assert.Equal(GpuBackendKind.MetalNative, provision.Backend);

        native.reason = nativeReason;
        fixed (byte* operation = "setLayer:\0"u8)
        {
            if (expected == MetalBackendCreationRefusal.NativeLayerUnavailable)
                native.driver_call = (sbyte*)operation;
            var layer = Assert.IsType<MetalBackendCreationStateException>(
                CppMetalWindowedDevice.ProjectRefusal(in native, "Cocoa layer unavailable."));
            Assert.Equal(expected, layer.Reason);
            Assert.Equal(GpuWindowKind.Cocoa, layer.WindowKind);
            Assert.Equal(nameof(IGpuBackendProvider.CreateForWindow), layer.Operation);
            bool unavailable = expected == MetalBackendCreationRefusal.NativeLayerUnavailable;
            Assert.Equal(unavailable ? "CAMetalLayer" : null, layer.NativeClass);
            Assert.Equal(unavailable ? "setLayer:" : null, layer.NativeOperation);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CandidateCarriesDrawableReadinessSeparatelyFromThePixelExtent(bool ready)
    {
        var host = new GpuWindowHostRequest(new(new(GpuWindowKind.Cocoa, 1), 320, 240, true), ready);
        var request = CppMetalWindowedDevice.BuildRequest(in host);
        Assert.Equal(host.Device.Width, request.width);
        Assert.Equal(host.Device.Height, request.height);
        Assert.Equal(ready, (request.flags & (uint)khaoz_gpu_window_flag.KHAOZ_GPU_WINDOW_DRAWABLE_AVAILABLE) != 0);
    }
}
