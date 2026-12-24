using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using KhaozEngine.Gpu.Qualification;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using KhaozEngine.Tests.Windowing;
using KhaozEngine.Windowing;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed class QualificationStartupTests
{
    [Theory]
    [InlineData("vulkan-native")]
    [InlineData("metal-native")]
    public Task PinnedRegistrationSeatsTheCandidateInTheApiSlot(string pin) => Run(pin, "register");

    [Theory]
    [InlineData("vulkan-native", "custom-before")]
    [InlineData("vulkan-native", "custom-after")]
    [InlineData("metal-native", "custom-before")]
    [InlineData("metal-native", "custom-after")]
    public Task CustomProviderRemainsAuthoritative(string pin, string scenario) => Run(pin, scenario);

    [MetalWindowFixtureFact]
    [Trait("Category", "MetalWindowQualification")]
    public Task PinnedCandidateStartsOnTheBorrowedCocoaWindow()
        => Run("metal-native", "cocoa", Environment.GetEnvironmentVariable("KE_METAL_WINDOW_PRODUCT_LIBRARY"));

    [NativeFact]
    public Task PinnedStartupReportsMissingPresentationHandles()
        => PlatformReplayProcess.Run("qualification-handles", fixture: false, backendPin: "metal-native");

    [Theory]
    [InlineData("vulkan-native", "stock-pinned")]
    [InlineData("", "stock-blank")]
    [InlineData(null, "stock-registered")]
    [InlineData(null, "stock-other-device")]
    public Task AStockStartShowsOnlyTheEnginesOwnDefault(string? pin, string scenario) => Run(pin, scenario);

    static Task Run(string? pin, string scenario, string? image = null)
    {
        var environment = new Dictionary<string, string?>
        {
            [GpuBackendSelector.EnvVarName] = pin,
            ["KE_WINDOW_PROVIDER"] = "silk",
        };
        if (scenario == "cocoa")
        {
            environment["KE_METAL_VALIDATION"] = "on";
            environment["MTL_DEBUG_LAYER"] = "1";
            environment["MTL_CAPTURE_ENABLED"] = "0";
        }
        return NativeTestProcess.Run(typeof(QualificationStartupTests).Assembly, environment, image, "gpu-qualification", scenario);
    }

    internal static int RunScenario(string scenario)
    {
        if (scenario.StartsWith("stock-", StringComparison.Ordinal))
        {
            VerifyStock(scenario);
            return 0;
        }

        var selection = GpuBackendSelector.Resolve();
        var backend = selection.Backend;
        GpuBackendProviders.Unregister(backend);
        var custom = new CustomProvider();
        if (scenario == "custom-before") GpuBackendProviders.Register(backend, custom);
        var startup = CandidateStartup.RegisterPinned();
        if (scenario == "custom-after") GpuBackendProviders.Register(backend, custom);

        var expectedProvider = backend == GpuBackendKind.MetalNative ? typeof(CppMetalProvider) : typeof(CppVulkanProvider);
        if (scenario is "custom-before" or "custom-after")
        {
            Assert.Same(custom, GpuBackendProviders.Require(backend));
            var refusal = Assert.Throws<StartupProviderMismatchException>(startup.RequireRegisteredProvider);
            Assert.Equal(StartupProviderRefusal.WrongProvider, refusal.Reason);
            Assert.Equal(selection.RequestedOverride, refusal.Pin);
            Assert.Equal(expectedProvider.FullName, refusal.ExpectedProvider);
            Assert.Equal(typeof(CustomProvider).FullName, refusal.ActualProvider);
            Assert.Throws<CustomProviderReached>(() => startup.OpenHeadless());
        }
        else
        {
            var provider = GpuBackendProviders.Require(backend);
            Assert.IsType(expectedProvider, provider);
            CandidateStartup.RegisterPinned();
            Assert.Same(provider, GpuBackendProviders.Require(backend));
            if (scenario == "cocoa") VerifyCocoa(startup);
        }
        return 0;
    }

    static void VerifyStock(string scenario)
    {
        foreach (var kind in Enum.GetValues<GpuBackendKind>()) GpuBackendProviders.Unregister(kind);
        if (scenario is "stock-pinned" or "stock-blank")
        {
            var pinned = Assert.Throws<StockStartupException>(StockStartup.RequireUntouched);
            Assert.Equal((StockStartupRefusal.BackendPinned, scenario == "stock-blank" ? "" : "vulkan-native"), (pinned.Reason, pinned.Pin));
            return;
        }

        StockStartup.RequireUntouched();
        var backend = GpuBackendSelector.ProbeOS(GpuBackendSelector.DetectOS());
        var provider = new OtherDeviceProvider(backend);
        GpuBackendProviders.Register(backend, provider);
        if (scenario == "stock-registered")
        {
            var registered = Assert.Throws<StockStartupException>(StockStartup.RequireUntouched);
            Assert.Equal((StockStartupRefusal.ProviderRegistered, backend, typeof(OtherDeviceProvider).FullName),
                (registered.Reason, registered.Backend, registered.Provider));
            return;
        }

        using var result = StockStartup.OpenHeadless();
        Assert.Null(result.Host);
        Assert.True(provider.DeviceClosed);
        var report = RoundTrip(result.Report);
        Assert.Equal((null, backend, null), (report.Pin, report.Backend, report.Started));
        var refusal = Assert.IsType<StockDefaultRefusal>(report.Refusal);
        Assert.Equal((GpuBackendSource.OsProbe, typeof(OtherDeviceProvider).FullName, typeof(FakeGpuDevice).FullName),
            (refusal.SelectionSource, refusal.Provider, refusal.Device));
    }

    static void VerifyCocoa(CandidateStartup startup)
    {
        using var result = startup.OpenWindow(() => new AppWindow("Hidden qualified Cocoa", 64, 48, PresentMode.Immediate,
            FrameCap.Uncapped, focusOnLaunch: false));
        var device = Assert.IsType<CppMetalWindowDevice>(result.Host?.GpuDevice);
        Assert.NotNull(device.SwapchainFramebuffer);

        var report = RoundTrip(result.Report);
        Assert.Null(report.Refusal);
        Assert.Equal(StartupRuntimeMode.Jit, report.RuntimeMode);
        Assert.Equal(GpuBackendKind.MetalNative, report.Backend);
        Assert.Equal("metal-native", report.Pin);
        var success = Assert.IsType<StartupSuccess>(report.Started);
        Assert.True(success.Validation.ApiRequested);
        Assert.True(success.Validation.ApiArmed);
        Assert.False(string.IsNullOrWhiteSpace(success.Validation.DeviceClass));
        Assert.Null(success.Validation.ErrorCount);
        Assert.Equal(GpuBackendKind.MetalNative, success.Adapter.NativeBackend);
        Assert.Equal(GpuBackendSource.EnvironmentOverride, success.SelectionSource);
        Assert.Equal(GpuWindowKind.Cocoa, success.WindowKind);
        Assert.Equal(typeof(CppMetalProvider).FullName, success.Provider.Type);
        Assert.Equal(typeof(CppMetalWindowDevice).FullName, success.Device.Type);
        Assert.Equal(typeof(CppMetalWindowDevice).Assembly.FullName, success.Device.Assembly);
        Assert.Equal(typeof(GpuDeviceContext).Assembly.FullName, success.GpuAssembly.Assembly);
        Assert.Equal(typeof(AppWindow).Assembly.FullName, success.WindowingAssembly!.Assembly);
        Assert.Equal(typeof(KhaozNative).Assembly.FullName, success.NativeAssembly.Assembly);
        Assert.Equal(typeof(CandidateStartup).Assembly.FullName, success.QualificationAssembly.Assembly);
        Assert.Equal(device.Capabilities.DeviceName, success.Adapter.Name);
        string relativeImage = Path.Combine("runtimes", "osx-arm64", "native", "libkhaoz_native.dylib");
        Assert.EndsWith(Path.DirectorySeparatorChar + relativeImage, success.NativeModule.Path);
        using var file = File.OpenRead(Path.Combine(AppContext.BaseDirectory, relativeImage));
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(file)), success.NativeModule.Sha256);
        Assert.Equal(KhaozNative.KHAOZ_NATIVE_ABI_VERSION, success.NativeModule.ExpectedAbi);
        Assert.Equal(KhaozNative.KHAOZ_NATIVE_ABI_VERSION, success.NativeModule.ActualAbi);
    }

    internal static void VerifyOffscreenHandleRefusal()
    {
        GpuBackendProviders.Unregister(GpuBackendKind.MetalNative);
        using var result = CandidateStartup.RegisterPinned().OpenWindow(() => new AppWindow("offscreen", 64, 48));
        Assert.Null(result.Host);
        var report = RoundTrip(result.Report);
        Assert.Null(report.Started);
        Assert.Equal(GpuBackendKind.MetalNative, report.Backend);
        var refusal = Assert.IsType<WindowHandleStartupRefusal>(report.Refusal);
        Assert.Equal(nameof(NativeWindowHandleException), refusal.Family);
        Assert.Equal(NativeWindowHandleFailureReason.NoNativeHandles, refusal.Reason);
    }

    static StartupReport RoundTrip(StartupReport report)
    {
        using var json = new MemoryStream();
        report.Write(json);
        json.Position = 0;
        return Assert.IsType<StartupReport>(JsonSerializer.Deserialize(json, StartupJson.Default.StartupReport));
    }

    sealed class CustomProvider : IGpuBackendProvider
    {
        public bool IsSupported() => throw new InvalidOperationException("Pinned creation must skip the probe.");
        public GpuProviderDevice CreateHeadless() => throw new CustomProviderReached();
        public GpuProviderDevice CreateForWindow(in GpuWindowedDeviceRequest request) => throw new CustomProviderReached();
    }

    sealed class CustomProviderReached : Exception;

    sealed class OtherDeviceProvider(GpuBackendKind backend) : IGpuBackendProvider
    {
        public bool IsSupported() => true;
        internal bool DeviceClosed { get; private set; }
        public GpuProviderDevice CreateHeadless()
            => new(new FakeGpuDevice(backend) { OnDispose = () => DeviceClosed = true }, null, null);
        public GpuProviderDevice CreateForWindow(in GpuWindowedDeviceRequest request) => throw new CustomProviderReached();
    }
}
