using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using KhaozEngine.Diagnostics;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.D3D11.Internal;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Gpu.Metal;
using KhaozEngine.Gpu.Metal.Internal;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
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

    [Theory]
    [InlineData(0)]
    [InlineData(41)]
    public void CandidateLeasesAPlatformWindowInsteadOfItsHandles(int platformWindow)
    {
        IGpuBackendProvider provider = new CppMetalProvider();
        var preparation = Assert.IsAssignableFrom<IGpuWindowHostPreparation>(provider);
        var host = new GpuWindowHostRequest(new(new(GpuWindowKind.Cocoa, 7), 320, 240, false), PlatformWindow: platformWindow);
        if (!OperatingSystem.IsMacOS())
        {
            var platform = Assert.Throws<MetalBackendCreationUnsupportedException>(() => preparation.PrepareWindow(in host));
            Assert.Equal(MetalBackendCreationRefusal.CandidateHeadlessOnly, platform.Reason);
            Assert.Equal(GpuWindowKind.Cocoa, platform.WindowKind);
            return;
        }

        var prepared = preparation.PrepareWindow(in host);
        Assert.Equal(host, prepared);
        var sent = CppMetalWindowedDevice.BuildRequest(in prepared).window;
        var expected = platformWindow == 0 ? (khaoz_gpu_window_kind.KHAOZ_GPU_WINDOW_COCOA, 7ul, 0ul)
            : (khaoz_gpu_window_kind.KHAOZ_GPU_WINDOW_PLATFORM, 41ul, 0ul);
        Assert.Equal(expected, ((khaoz_gpu_window_kind)sent.kind, sent.window, sent.display_or_module));
    }

    [NativeTheory]
    [InlineData((uint)KHAOZ_GPU_REASON_WINDOW_PLATFORM_LEASE_UNAVAILABLE,
        MetalBackendCreationRefusal.PlatformWindowLeaseUnavailable)]
    [InlineData((uint)KHAOZ_GPU_REASON_WINDOW_THREAD, MetalBackendCreationRefusal.WindowOwnerThreadRequired)]
    [InlineData((uint)KHAOZ_GPU_REASON_WINDOW_HANDLES, MetalBackendCreationRefusal.InvalidWindowHandles)]
    public unsafe void CandidatePlatformWindowRefusalNamesTheRealWindowKind(uint reason, MetalBackendCreationRefusal expected)
    {
        var host = new GpuWindowHostRequest(new(new(GpuWindowKind.Cocoa, 7), 320, 240, false), PlatformWindow: 41);
        var failure = Record.Exception(() => CppMetalWindowedDevice.OpenFixture(in host, (_, _, refusal) =>
        {
            *refusal = new()
            {
                reason = reason,
                actual_kind = (uint)khaoz_gpu_window_kind.KHAOZ_GPU_WINDOW_PLATFORM,
                invalid_value = (uint)khaoz_gpu_backend.KHAOZ_GPU_BACKEND_METAL,
            };
            return (int)khaoz_status_code.KHAOZ_ERROR_UNSUPPORTED;
        }));
        var (actual, kind) = failure switch
        {
            MetalBackendCreationArgumentException argument => (argument.Reason, argument.WindowKind),
            MetalBackendCreationUnsupportedException unsupported => (unsupported.Reason, unsupported.WindowKind),
            _ => throw new InvalidOperationException("The candidate returned no typed refusal.", failure),
        };
        Assert.Equal(OperatingSystem.IsMacOS() ? expected : MetalBackendCreationRefusal.CandidateHeadlessOnly, actual);
        Assert.Equal(GpuWindowKind.Cocoa, kind);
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
    [InlineData((uint)KHAOZ_GPU_REASON_DRIVER, MetalBackendCreationRefusal.CommandQueueUnavailable)]
    [InlineData((uint)KHAOZ_GPU_REASON_NO_DEVICES, MetalBackendCreationRefusal.EligibleDeviceMissing)]
    public unsafe void CandidateWindowedMachineFailuresAreTyped(uint nativeReason, MetalBackendCreationRefusal expected)
    {
        var native = new khaoz_gpu_refusal { reason = nativeReason };
        fixed (byte* operation = "newCommandQueue\0"u8, name = "Refused GPU\0"u8)
        {
            bool queue = expected == MetalBackendCreationRefusal.CommandQueueUnavailable;
            if (queue)
            {
                native.driver_call = (sbyte*)operation;
                native.device_name = (sbyte*)name;
            }
            var failure = Assert.IsType<MetalBackendCreationStateException>(
                CppMetalWindowedDevice.ProjectRefusal(in native, "Metal creation failed."));
            Assert.Equal(expected, failure.Reason);
            Assert.Equal(GpuWindowKind.Cocoa, failure.WindowKind);
            Assert.Equal(nameof(IGpuBackendProvider.CreateForWindow), failure.Operation);
            Assert.Equal(queue ? "newCommandQueue" : "Metal creation failed.", failure.Detail);
            Assert.Equal(queue ? "Refused GPU" : null, failure.DeviceName);
        }
    }

    [Fact]
    public void CandidateNamesAPlatformWindowThatIsNotCocoa()
    {
        var native = new khaoz_gpu_refusal
        {
            reason = (uint)KHAOZ_GPU_REASON_WINDOW_KIND,
            actual_kind = (uint)khaoz_gpu_window_kind.KHAOZ_GPU_WINDOW_WIN32,
        };
        var failure = Assert.IsType<MetalBackendCreationArgumentException>(
            CppMetalWindowedDevice.ProjectRefusal(in native, "The host is not a Cocoa window."));
        Assert.Equal(MetalBackendCreationRefusal.WindowKindUnsupported, failure.Reason);
        Assert.Equal(GpuWindowKind.Win32, failure.ActualWindowKind);
        Assert.Equal(GpuWindowKind.Cocoa, failure.RequiredWindowKind);
    }

    [Fact]
    public void ACandidateDeviceLostDuringCreationKeepsItsQueueReason()
    {
        var native = new khaoz_gpu_refusal { reason = (uint)KHAOZ_GPU_REASON_DEVICE_LOST, driver_result = 4 };
        var failure = Assert.IsType<MetalQueueException>(
            CppMetalWindowedDevice.ProjectRefusal(in native, "A Metal command buffer failed."));
        Assert.Equal(MetalQueueRefusal.DeviceLost, failure.Reason);
        Assert.Equal(4, failure.DriverErrorCode);
    }

    [Theory]
    [InlineData("UnsupportedRid", null)]
    [InlineData("AbiMismatch", NativeTestAbi.Stale)]
    [InlineData("MissingExport", NativeTestAbi.Current)]
    public void CandidateLibraryRefusalCarriesTheRidAndBothAbis(string status, uint? actual)
    {
        var cause = new NativeLibraryUnavailableException(
            new(Enum.Parse<NativeProbeStatus>(status), "osx-x64", NativeTestAbi.Current, actual));
        VerifyLibraryRefusal(CppMetalCreationRefusal.NativeLibrary(cause, "CreateForWindow", GpuWindowKind.Cocoa),
            "osx-x64", actual, GpuWindowKind.Cocoa);
    }

    [Fact]
    public async Task EveryCandidateCreationPathTypesAMissingLibrary()
    {
        if (OperatingSystem.IsMacOS())
        {
            await NativeTestProcess.RunWithoutLibrary(typeof(MetalCreationRefusalTests).Assembly, "metal-missing-library");
            return;
        }

        VerifyUnsupportedIsLoggedOnce(new CppMetalProvider());
        var platform = Assert.Throws<MetalBackendCreationPlatformException>(() => new CppMetalProvider().CreateHeadless());
        Assert.Equal(MetalBackendCreationRefusal.OperatingSystemUnsupported, platform.Reason);
    }

    internal static int VerifyMissingLibrary()
    {
        var provider = new CppMetalProvider();
        VerifyUnsupportedIsLoggedOnce(provider);
        var settings = provider.ResolveHeadlessSettings(new(false, false));
        var window = new GpuWindowedDeviceRequest(new(GpuWindowKind.Cocoa, 7), 320, 240, false);
        string rid = RuntimeInformation.RuntimeIdentifier;
        VerifyLibraryRefusal(Record.Exception(() => provider.CreateHeadless()), rid, null, null);
        VerifyLibraryRefusal(Record.Exception(() => provider.CreateHeadless(settings)), rid, null, null);
        VerifyLibraryRefusal(Record.Exception(() => provider.CreateForWindow(window)), rid, null, GpuWindowKind.Cocoa);
        return 0;
    }

    static void VerifyUnsupportedIsLoggedOnce(IGpuBackendProvider provider)
    {
        using var log = new LogCapture();
        Assert.False(provider.IsSupported());
        Assert.Equal(LogLevel.Info, Assert.Single(log.Entries).Level);
    }

    static void VerifyLibraryRefusal(Exception? error, string rid, uint? actualAbi, GpuWindowKind? window)
    {
        var refusal = Assert.IsType<MetalBackendCreationUnsupportedException>(error);
        Assert.Equal(MetalBackendCreationRefusal.NativeLibraryUnavailable, refusal.Reason);
        Assert.Equal(GpuBackendKind.MetalNative, refusal.Backend);
        Assert.Equal(rid, refusal.RuntimeIdentifier);
        Assert.Equal(NativeTestAbi.Current, refusal.ExpectedAbi);
        Assert.Equal(actualAbi, refusal.ActualAbi);
        Assert.Equal(window, refusal.WindowKind);
        Assert.IsType<NativeLibraryUnavailableException>(refusal.InnerException);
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
