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
    public async Task InstanceVersionRefusalsNameTheMissingRequirement(string scenario)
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
            IGpuHeadlessDiagnosticProvider provider = new CppVulkanProvider();
            var settings = provider.ResolveHeadlessSettings(new(false, false));
            fixture.Invoke(CandidateFixture.Command.FailNextInstanceCreation);
            AssertInitializationFailed(Record.Exception(() => provider.CreateHeadless(settings)), "vkCreateInstance");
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
        var refusal = VersionRefusal(command, diagnostic, fixture);
        if (diagnostic && command == CandidateFixture.Command.FailInstanceVersion)
        {
            AssertInitializationFailed(refusal, "vkEnumerateInstanceVersion");
            return 0;
        }

        // The fixture's loader answers a failed version query with VK_ERROR_INITIALIZATION_FAILED and an old one with 1.2.
        var (reason, requirement) = command switch
        {
            CandidateFixture.Command.FailInstanceVersion => (VulkanBackendCreationRefusal.MachineUnsupported, VulkanInstanceVersion.QueryFailed(-3)),
            CandidateFixture.Command.OmitInstanceVersion => (VulkanBackendCreationRefusal.DriverTooOld, VulkanInstanceVersion.MissingExport()),
            CandidateFixture.Command.LimitInstanceVersion => (VulkanBackendCreationRefusal.DriverTooOld,
                VulkanInstanceVersion.BelowFloor((1u << 22) | (2u << 12))),
            CandidateFixture.Command.OmitCreateInstance => (VulkanBackendCreationRefusal.MachineUnsupported,
                VulkanGlobalEntryPoints.MissingEntryPoint("vkCreateInstance")),
            _ => (VulkanBackendCreationRefusal.MachineUnsupported,
                VulkanGlobalEntryPoints.MissingEntryPoint("vkEnumerateInstanceExtensionProperties")),
        };
        var actual = Assert.IsType<VulkanBackendCreationUnsupportedException>(refusal);
        Assert.Equal((reason, requirement.Text), (actual.Reason, actual.MissingRequirement));
        Assert.Equal("GpuBackendSelector.IsBackendSupported", actual.Probe);
        Assert.Null(actual.DriverPackage);
        Assert.Null(actual.LoaderExceptionType);
        return 0;
    }

    static void AssertInitializationFailed(Exception? refusal, string call)
    {
        var error = Assert.IsType<VulkanResultException>(refusal);
        Assert.Equal((VulkanResultRefusal.NativeCallFailed, call, -3, "VK_ERROR_INITIALIZATION_FAILED"),
            (error.Reason, error.Call, error.ResultCode, error.ResultToken));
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
        Assert.Equal(ordinary, CreationReason(VersionRefusal(command, diagnostic: false, fixture)));
        Assert.Equal(frozen, CreationReason(VersionRefusal(command, diagnostic: true, fixture)));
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
        var provider = new CppVulkanProvider();
        GpuBackendProviders.Register(selection.Backend, provider);
        fixture.Invoke(CandidateFixture.Command.FailInstanceVersion);
        if (fallback == selection.Backend)
        {
            Assert.NotNull(GpuDeviceContext.PreflightProvider(selection, allowFallback: true, out var selected));
            Assert.Same(provider, selected);
            return;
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

    sealed class UnavailableFallback(Exception failure) : IGpuBackendProvider
    {
        public bool IsSupported() => true;
        public GpuProviderDevice CreateHeadless() => throw failure;
        public GpuProviderDevice CreateForWindow(in GpuWindowedDeviceRequest request) => throw failure;
    }

    static Exception VersionRefusal(CandidateFixture.Command command, bool diagnostic, CandidateFixture fixture)
    {
        var provider = new CppVulkanProvider();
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
