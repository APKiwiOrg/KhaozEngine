using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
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
    public async Task InstanceVersionRefusalsMatchControl(string scenario)
    {
        DirectoryInfo probe = Directory.CreateTempSubdirectory("ke-vk-version-");
        try
        {
            bool mac = OperatingSystem.IsMacOS();
            string loader = Path.Combine(probe.FullName, mac ? "libvulkan.dylib" : "libvulkan.so.1");
            File.CreateSymbolicLink(loader, FixturePath("KHAOZ_NATIVE_VULKAN_LOADER"));
            var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
            {
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            start.Environment[mac ? "DYLD_LIBRARY_PATH" : "LD_LIBRARY_PATH"] = probe.FullName;
            start.Environment["KHAOZ_NATIVE_VULKAN_LOADER"] = loader;
            if (!mac && !start.Environment.ContainsKey("KE_GPU_FIXTURE_SYSTEM_LOADER"))
                start.Environment["KE_GPU_FIXTURE_SYSTEM_LOADER"] = "/usr/lib/x86_64-linux-gnu/libvulkan.so.1";
            start.ArgumentList.Add(typeof(CandidateTests).Assembly.Location);
            start.ArgumentList.Add(scenario);
            await VerifyLoaderProbe(start);
        }
        finally
        {
            probe.Delete(recursive: true);
        }
    }

    static int VerifyInstanceVersion(string scenario)
    {
        using var fixture = new CandidateFixture();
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
            _ => throw new ArgumentOutOfRangeException(nameof(scenario)),
        };
        bool diagnostic = scenario.StartsWith("version-diagnostic-", StringComparison.Ordinal);
        Exception control = VersionRefusal(new VulkanBackendProvider(), command, diagnostic, fixture);
        Exception candidate = VersionRefusal(KhaozEngineVulkan.CreateCandidate(), command, diagnostic, fixture);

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
            Assert.Equal(VulkanBackendCreationRefusal.MachineUnsupported, expected.Reason);
            Assert.Equal(expected.Reason, actual.Reason);
            Assert.Equal("GpuBackendSelector.IsBackendSupported", expected.Probe);
            Assert.Equal(expected.Probe, actual.Probe);
            Assert.NotEmpty(expected.MissingRequirement!);
            Assert.Equal(expected.MissingRequirement, actual.MissingRequirement);
            Assert.Null(expected.DriverPackage);
            Assert.Null(actual.DriverPackage);
            Assert.Null(expected.LoaderExceptionType);
            Assert.Null(actual.LoaderExceptionType);
        }
        return 0;
    }

    static void AssertVersionFallback(CandidateFixture fixture)
    {
        var selection = new GpuBackendSelection(GpuBackendKind.VulkanNative, GpuBackendSource.UserPreference, null);
        GpuBackendKind fallback = GpuBackendSelector.ProbeOS(GpuBackendSelector.DetectOS());
        foreach (IGpuBackendProvider provider in new[] { new VulkanBackendProvider(), KhaozEngineVulkan.CreateCandidate() })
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
