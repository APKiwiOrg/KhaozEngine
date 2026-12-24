using System;
using System.Diagnostics;
using System.Threading.Tasks;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Gpu.Vulkan.Internal;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    [NativeTheory]
    [Trait("VulkanFixture", "Required")]
    [InlineData("version-select-negative")]
    [InlineData("version-select-missing")]
    [InlineData("version-select-low")]
    [InlineData("version-fallback-negative")]
    [InlineData("version-diagnostic-negative")]
    [InlineData("version-diagnostic-missing")]
    [InlineData("version-diagnostic-low")]
    [InlineData("version-select-missing-create")]
    [InlineData("version-select-missing-extensions")]
    [InlineData("version-diagnostic-missing-create")]
    [InlineData("version-diagnostic-missing-extensions")]
    [InlineData("version-globals-create-failure")]
    [InlineData("version-omit-layers")]
    [InlineData("version-adapters-none")]
    [InlineData("version-adapters-zero")]
    [InlineData("version-adapters-rejected")]
    [InlineData("version-adapters-low")]
    public async Task InstanceVersionRefusalsMatchControl(string scenario)
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        start.ArgumentList.Add(typeof(CandidateTests).Assembly.Location);
        start.ArgumentList.Add(scenario);
        await VerifyLoaderProbe(start);
    }

    static int VerifyInstanceVersion(string scenario)
    {
        PointSilkAt(FixturePath("KHAOZ_NATIVE_VULKAN_LOADER"));
        using var fixture = new CandidateFixture();
        if (scenario == "version-omit-layers")
        {
            AssertMissingLayerCommand(fixture);
            return 0;
        }

        if (scenario.StartsWith("version-adapters-", StringComparison.Ordinal))
        {
            AssertAdapterReasons(scenario, fixture);
            return 0;
        }

        if (scenario == "version-globals-create-failure")
        {
            foreach (var provider in new IGpuHeadlessDiagnosticProvider[] { new VulkanBackendProvider(), new CppVulkanProvider() })
            {
                fixture.Invoke(CandidateFixture.Command.FailNextInstanceCreation);
                var settings = provider.ResolveHeadlessSettings(new(false, false));
                var error = Assert.Throws<VulkanResultException>(() => provider.CreateHeadless(settings));
                Assert.Equal(VulkanResultRefusal.NativeCallFailed, error.Reason);
                Assert.Equal("vkCreateInstance", error.Call);
                Assert.Equal(-3, error.ResultCode);
                Assert.Equal("VK_ERROR_INITIALIZATION_FAILED", error.ResultToken);
            }
            return 0;
        }

        if (scenario == "version-fallback-negative")
        {
            AssertVersionFallback(fixture);
            return 0;
        }

        var command = scenario switch
        {
            "version-select-negative" or "version-diagnostic-negative" => CandidateFixture.Command.FailInstanceVersion,
            "version-select-missing" or "version-diagnostic-missing" => CandidateFixture.Command.OmitInstanceVersion,
            "version-select-low" or "version-diagnostic-low" => CandidateFixture.Command.LimitInstanceVersion,
            "version-select-missing-create" or "version-diagnostic-missing-create" => CandidateFixture.Command.OmitCreateInstance,
            "version-select-missing-extensions" or "version-diagnostic-missing-extensions" => CandidateFixture.Command.OmitInstanceExtensions,
            _ => throw new ArgumentOutOfRangeException(nameof(scenario)),
        };
        bool diagnostic = scenario.StartsWith("version-diagnostic-", StringComparison.Ordinal);
        Exception control = VersionRefusal(new VulkanBackendProvider(), command, diagnostic, fixture);
        Exception candidate = VersionRefusal(new CppVulkanProvider(), command, diagnostic, fixture);

        if (diagnostic && command == CandidateFixture.Command.FailInstanceVersion)
        {
            foreach (var error in new[] { control, candidate })
            {
                var native = Assert.IsType<VulkanResultException>(error);
                Assert.Equal(VulkanResultRefusal.NativeCallFailed, native.Reason);
                Assert.Equal("vkEnumerateInstanceVersion", native.Call);
                Assert.Equal(-3, native.ResultCode);
                Assert.Equal("VK_ERROR_INITIALIZATION_FAILED", native.ResultToken);
            }
        }
        else
        {
            var expected = Assert.IsType<VulkanBackendCreationUnsupportedException>(control);
            var actual = Assert.IsType<VulkanBackendCreationUnsupportedException>(candidate);
            var reason = command is CandidateFixture.Command.OmitInstanceVersion or CandidateFixture.Command.LimitInstanceVersion
                ? VulkanBackendCreationRefusal.DriverTooOld : VulkanBackendCreationRefusal.MachineUnsupported;
            Assert.Equal((reason, reason), (expected.Reason, actual.Reason));
            // The fixture's loader answers a failed version query with VK_ERROR_INITIALIZATION_FAILED and an old one with 1.2.
            string requirement = command switch
            {
                CandidateFixture.Command.FailInstanceVersion => VulkanInstanceVersion.QueryFailed(-3).Text,
                CandidateFixture.Command.OmitInstanceVersion => VulkanInstanceVersion.MissingExport().Text,
                CandidateFixture.Command.LimitInstanceVersion => VulkanInstanceVersion.BelowFloor((1u << 22) | (2u << 12)).Text,
                CandidateFixture.Command.OmitCreateInstance => VulkanGlobalEntryPoints.MissingEntryPoint("vkCreateInstance").Text,
                _ => VulkanGlobalEntryPoints.MissingEntryPoint("vkEnumerateInstanceExtensionProperties").Text,
            };
            Assert.Equal((requirement, requirement), (expected.MissingRequirement, actual.MissingRequirement));
            Assert.Equal("GpuBackendSelector.IsBackendSupported", expected.Probe);
            Assert.Equal(expected.Probe, actual.Probe);
            Assert.NotEmpty(expected.MissingRequirement!);
            if (command == CandidateFixture.Command.OmitCreateInstance)
                Assert.Contains("vkCreateInstance", expected.MissingRequirement);
            if (command == CandidateFixture.Command.OmitInstanceExtensions)
                Assert.Contains("vkEnumerateInstanceExtensionProperties", expected.MissingRequirement);
            Assert.Equal(expected.MissingRequirement, actual.MissingRequirement);
            Assert.Null(expected.DriverPackage);
            Assert.Null(actual.DriverPackage);
            Assert.Null(expected.LoaderExceptionType);
            Assert.Null(actual.LoaderExceptionType);
        }
        return 0;
    }

    static void AssertAdapterReasons(string scenario, CandidateFixture fixture)
    {
        var (command, ordinary, frozen) = scenario switch
        {
            "version-adapters-none" or "version-adapters-zero" => (scenario == "version-adapters-none"
                ? CandidateFixture.Command.NoDevices : CandidateFixture.Command.EmptyDeviceList,
                VulkanBackendCreationRefusal.DriverMissing, VulkanBackendCreationRefusal.PhysicalDevicesMissing),
            "version-adapters-rejected" => (CandidateFixture.Command.RejectAdapters, VulkanBackendCreationRefusal.EligibleDeviceMissing,
                VulkanBackendCreationRefusal.EligibleDeviceMissing),
            _ => (CandidateFixture.Command.LimitAdapterVersion, VulkanBackendCreationRefusal.DriverTooOld,
                VulkanBackendCreationRefusal.DriverTooOld),
        };
        Environment.SetEnvironmentVariable(VulkanValidation.EnvVarName, "off");
        foreach (var create in new Func<IGpuBackendProvider>[] { () => new VulkanBackendProvider(), () => new CppVulkanProvider() })
        {
            Assert.Equal(ordinary, CreationReason(VersionRefusal(create(), command, diagnostic: false, fixture)));
            Assert.Equal(frozen, CreationReason(VersionRefusal(create(), command, diagnostic: true, fixture)));
        }

        fixture.Invoke(command);
        var window = Record.Exception(() =>
        {
            using var device = new VulkanBackendProvider().CreateForWindow(new(new(GpuWindowKind.X11, 1, 1), 320, 240, true)).Device;
        });
        Assert.Equal(ordinary, CreationReason(window));
        Assert.Equal(ordinary == VulkanBackendCreationRefusal.DriverMissing ? "mesa-vulkan-drivers" : null,
            Assert.IsType<VulkanBackendCreationUnsupportedException>(window).DriverPackage);
    }

    static VulkanBackendCreationRefusal CreationReason(Exception? refusal) => refusal switch
    {
        VulkanBackendCreationUnsupportedException error => error.Reason,
        VulkanBackendCreationStateException error => error.Reason,
        GpuDiagnosticFailureException transport => CreationReason(transport.Failures[0].Error),
        _ => throw new InvalidOperationException("The creation ended without a reason of its refusal family.", refusal),
    };

    static void AssertMissingLayerCommand(CandidateFixture fixture)
    {
        const string omitted = "vkEnumerateInstanceLayerProperties";
        var control = new VulkanBackendProvider();
        var settings = control.ResolveHeadlessSettings(new(false, false));
        fixture.Invoke(CandidateFixture.Command.OmitInstanceLayers);
        fixture.Invoke(CandidateFixture.Command.FailNextInstanceCreation);
        AssertMissingLoaderCommand(Record.Exception(() =>
        {
            using var device = control.CreateHeadless(settings).Device;
        }), omitted);

        fixture.Invoke(CandidateFixture.Command.OmitInstanceLayers);
        Assert.Contains("vkCreateInstance returned VK_ERROR_INITIALIZATION_FAILED", VulkanSupportProbe.MissingRequirement()?.Text);

        var candidate = new CppVulkanProvider();
        fixture.Invoke(CandidateFixture.Command.OmitInstanceLayers);
        Assert.True(candidate.IsSupported());

        Environment.SetEnvironmentVariable(VulkanValidation.EnvVarName, "0");
        fixture.Invoke(CandidateFixture.Command.OmitInstanceLayers);
        AssertMissingLoaderCommand(Record.Exception(() =>
        {
            using var device = candidate.CreateHeadless().Device;
        }), omitted);

        var diagnostic = Assert.IsAssignableFrom<IGpuHeadlessDiagnosticProvider>(candidate);
        var candidateSettings = diagnostic.ResolveHeadlessSettings(new(false, false));
        fixture.Invoke(CandidateFixture.Command.OmitInstanceLayers);
        AssertMissingLoaderCommand(Record.Exception(() =>
        {
            using var device = diagnostic.CreateHeadless(candidateSettings).Device;
        }), omitted);
    }

    static void AssertVersionFallback(CandidateFixture fixture)
    {
        var selection = new GpuBackendSelection(GpuBackendKind.VulkanNative, GpuBackendSource.UserPreference, null);
        GpuBackendKind fallback = GpuBackendSelector.ProbeOS(GpuBackendSelector.DetectOS());
        foreach (IGpuBackendProvider provider in new IGpuBackendProvider[] { new VulkanBackendProvider(), new CppVulkanProvider() })
        {
            GpuBackendProviders.Register(selection.Backend, provider);
            fixture.Invoke(CandidateFixture.Command.FailInstanceVersion);
            if (fallback == selection.Backend)
            {
                Assert.NotNull(GpuDeviceContext.PreflightProvider(selection, allowFallback: true, out var selected));
                Assert.Same(provider, selected);
                continue;
            }

            var failure = new InvalidOperationException("The fixture fallback cannot create a device.");
            GpuBackendProviders.Register(fallback, new UnavailableFallback(failure));
            var error = Assert.Throws<GpuNoUsableBackendException>(() => GpuDeviceContext.CreateHeadless(selection));
            Assert.Equal(GpuNoUsableBackendRefusal.RequestedMachineUnsupported, error.Reason);
            Assert.Equal(selection.Backend, error.RequestedBackend);
            Assert.Equal(fallback, error.FallbackBackend);
            Assert.Same(failure, error.FallbackFailure);
            Assert.Same(failure, error.InnerException);
        }
    }

    sealed class UnavailableFallback(Exception failure) : IGpuBackendProvider
    {
        public bool IsSupported() => true;
        public GpuProviderDevice CreateHeadless() => throw failure;
        public GpuProviderDevice CreateForWindow(in GpuWindowedDeviceRequest request) => throw failure;
    }

    static Exception VersionRefusal(IGpuBackendProvider provider, CandidateFixture.Command command, bool diagnostic,
        CandidateFixture fixture)
    {
        fixture.Invoke(command);
        Assert.False(provider.IsSupported());
        fixture.Invoke(command);
        if (!diagnostic)
            return Assert.IsAssignableFrom<Exception>(Record.Exception(() =>
            {
                using var device = provider.CreateHeadless().Device;
            }));

        var frozen = Assert.IsAssignableFrom<IGpuHeadlessDiagnosticProvider>(provider);
        var settings = frozen.ResolveHeadlessSettings(new(false, false));
        return Assert.IsAssignableFrom<Exception>(Record.Exception(() =>
        {
            using var device = frozen.CreateHeadless(settings).Device;
        }));
    }
}
