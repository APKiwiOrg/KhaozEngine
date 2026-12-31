using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Gpu.Qualification;
using KhaozEngine.Gpu.Vulkan.Internal;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Tests.Native;
using Xunit;
using static KhaozEngine.Gpu.Vulkan.VulkanBackendCreationRefusal;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    [NativeTheory]
    [InlineData("on")]
    [InlineData("off")]
    public Task PinnedVulkanHeadlessStartupReportsTheAdapter(string validation)
        => NativeTestProcess.Run(typeof(CandidateTests).Assembly, new Dictionary<string, string?>
        {
            [GpuBackendSelector.EnvVarName] = "vulkan-native",
            ["KE_VULKAN_VALIDATION"] = validation,
            ["KHAOZ_NATIVE_VULKAN_LOADER"] = Environment.GetEnvironmentVariable("KE_GPU_FIXTURE_SYSTEM_LOADER"),
        }, null, "qualification-headless", validation);

    static int VerifyQualificationHeadless(bool validationRequested)
    {
        using var result = CandidateStartup.RegisterPinned().OpenHeadless();
        var device = Assert.IsType<CppGpuDevice>(result.Host?.GpuDevice);
        var report = RoundTrip(result.Report);
        Assert.Null(report.Refusal);
        var started = Assert.IsType<StartupSuccess>(report.Started);
        Assert.Equal(GpuBackendKind.VulkanNative, report.Backend);
        Assert.Equal(GpuBackendKind.VulkanNative, started.Adapter.NativeBackend);
        Assert.Equal(GpuBackendSource.EnvironmentOverride, started.SelectionSource);
        Assert.Equal(typeof(CppVulkanProvider).FullName, started.Provider.Type);
        Assert.Equal(typeof(CppGpuDevice).FullName, started.Device.Type);
        Assert.Equal(validationRequested, started.Validation.ApiRequested);
        Assert.Equal(validationRequested, started.Validation.ApiArmed);
        Assert.Equal(0u, started.Validation.ErrorCount);
        Assert.Equal(device.Capabilities.DeviceName, started.Adapter.Name);
        Assert.Equal(device.DiagnosticConfiguration.AdapterKey, started.Adapter.Vulkan!.AdapterKey);
        Assert.Equal(device.DiagnosticConfiguration.Driver, started.Adapter.Vulkan.Driver);
        Assert.Null(started.Adapter.Vulkan.Presentation);
        return 0;
    }

    [NativeTheory]
    [InlineData("missing")]
    [InlineData("stale")]
    [InlineData("missing-pipeline-export")]
    [InlineData("missing-driver-loader")]
    [InlineData("no-compatible-driver")]
    public async Task PinnedStartupReportsLibraryAndDriverRefusals(string scenario)
    {
        string rid = RuntimeInformation.RuntimeIdentifier;
        string native = NativeFileName("khaoz_native");
        string? image = scenario switch
        {
            "missing" => null,
            "stale" => FixturePath("KE_GPU_STALE_NATIVE_LIBRARY"),
            "missing-pipeline-export" => FixturePath("KE_GPU_PARTIAL_NATIVE_LIBRARY"),
            _ => Path.Combine(AppContext.BaseDirectory, "runtimes", rid, "native", native),
        };
        var missing = Directory.CreateTempSubdirectory("ke-qualified-startup-");
        try
        {
            var environment = new Dictionary<string, string?>
            {
                [GpuBackendSelector.EnvVarName] = "vulkan-native",
                ["KE_VULKAN_VALIDATION"] = "off",
                ["KHAOZ_NATIVE_VULKAN_LOADER"] = scenario == "no-compatible-driver"
                    ? Environment.GetEnvironmentVariable("KE_GPU_FIXTURE_SYSTEM_LOADER") : Path.Combine(missing.FullName, "absent-loader"),
                ["VK_DRIVER_FILES"] = scenario == "no-compatible-driver" ? Path.Combine(missing.FullName, "absent-icd.json") : null,
            };
            await NativeTestProcess.RunWithNativeAsset(typeof(CandidateTests).Assembly, environment, image, "qualification", scenario);
        }
        finally
        {
            missing.Delete();
        }
    }

    [NativeTheory]
    [Trait("VulkanFixture", "Required")]
    [InlineData("no-physical-devices")]
    [InlineData("all-devices-rejected")]
    [InlineData("all-devices-too-old")]
    [InlineData("old-loader-api")]
    public Task PinnedStartupReportsAdapterAndVersionRefusals(string scenario)
        => NativeTestProcess.Run(typeof(CandidateTests).Assembly,
            new Dictionary<string, string?>
            {
                [GpuBackendSelector.EnvVarName] = "vulkan-native",
                ["KE_VULKAN_VALIDATION"] = "off",
            }, null, "qualification", scenario);

    static int VerifyQualificationRefusal(string scenario)
    {
        var command = scenario switch
        {
            "no-physical-devices" => CandidateFixture.Command.NoDevices,
            "all-devices-rejected" => CandidateFixture.Command.RejectAdapters,
            "all-devices-too-old" => CandidateFixture.Command.LimitAdapterVersion,
            "old-loader-api" => CandidateFixture.Command.LimitInstanceVersion,
            _ => (CandidateFixture.Command?)null,
        };
        using var fixture = command is not null ? new CandidateFixture() : null;
        if (command is { } value) fixture!.Invoke(value);
        // An elevated loader ignores VK_DRIVER_FILES and finds a driver from the registry.
        if (scenario == "no-compatible-driver" && OperatingSystem.IsWindows() && Environment.IsPrivilegedProcess)
            WindowsIntegrityLevel.LowerToMedium();

        var startup = CandidateStartup.RegisterPinned();
        using var result = startup.OpenHeadless();
        var report = RoundTrip(result.Report);
        Assert.Null(result.Host);
        Assert.Null(report.Started);
        Assert.Equal(GpuBackendKind.VulkanNative, report.Backend);
        Assert.Equal("vulkan-native", report.Pin);
        var refusal = Assert.IsType<VulkanStartupRefusal>(report.Refusal);
        switch (scenario)
        {
            case "missing": VerifyLibraryRefusal(refusal, NativeStartupReason.LoadFailed, null); break;
            case "stale": VerifyLibraryRefusal(refusal, NativeStartupReason.AbiMismatch, NativeTestAbi.Stale); break;
            case "missing-pipeline-export": VerifyLibraryRefusal(refusal, NativeStartupReason.MissingExport, ExpectedAbi); break;
            case "missing-driver-loader": VerifyMachineRefusal(refusal, DriverMissing, VulkanSupportProbe.NoLoaderResolved); break;
            case "no-compatible-driver": VerifyMachineRefusal(refusal, DriverMissing, "A compatible Vulkan driver"); break;
            case "old-loader-api": VerifyMachineRefusal(refusal, DriverTooOld, VulkanInstanceVersion.BelowFloor((1u << 22) | (2u << 12)).Text); break;
            case "no-physical-devices":
                Assert.Equal(nameof(VulkanBackendCreationStateException), refusal.Family);
                Assert.Equal(DriverMissing, refusal.Reason);
                Assert.Equal(0u, refusal.PhysicalDeviceCount);
                break;
            case "all-devices-rejected": VerifyRejectedDevices(startup, refusal, EligibleDeviceMissing); break;
            case "all-devices-too-old": VerifyRejectedDevices(startup, refusal, DriverTooOld); break;
            default: throw new ArgumentOutOfRangeException(nameof(scenario));
        }
        return 0;
    }

    static void VerifyRejectedDevices(CandidateStartup startup, VulkanStartupRefusal refusal, VulkanBackendCreationRefusal reason)
    {
        Assert.Equal(nameof(VulkanBackendCreationStateException), refusal.Family);
        Assert.Equal(reason, refusal.Reason);
        var names = Assert.IsAssignableFrom<IReadOnlyList<string>>(refusal.CandidateNames);
        var rejections = Assert.IsAssignableFrom<IReadOnlyList<string?>>(refusal.CandidateRejections);
        Assert.NotEmpty(names);
        Assert.Equal(names.Count, refusal.CandidateCount);
        Assert.Equal(names.Count, rejections.Count);
        Assert.All(names, name => Assert.False(string.IsNullOrWhiteSpace(name)));
        Assert.All(rejections, rejection => Assert.False(string.IsNullOrWhiteSpace(rejection)));

        using var witness = startup.OpenHeadless();
        var device = Assert.IsType<CppGpuDevice>(witness.Host?.GpuDevice);
        Assert.Contains(device.Capabilities.DeviceName, names);
    }

    static StartupReport RoundTrip(StartupReport report)
    {
        using var json = new MemoryStream();
        report.Write(json);
        json.Position = 0;
        return Assert.IsType<StartupReport>(JsonSerializer.Deserialize(json, StartupJson.Default.StartupReport));
    }

    static void VerifyLibraryRefusal(VulkanStartupRefusal refusal, NativeStartupReason reason, uint? actualAbi)
    {
        Assert.Equal(nameof(VulkanBackendCreationUnsupportedException), refusal.Family);
        Assert.Equal(VulkanBackendCreationRefusal.NativeLibraryUnavailable, refusal.Reason);
        Assert.Equal(RuntimeInformation.RuntimeIdentifier, refusal.RuntimeIdentifier);
        Assert.Equal(ExpectedAbi, refusal.ExpectedAbi);
        Assert.Equal(actualAbi, refusal.ActualAbi);
        Assert.Equal(new NativeStartupRefusal(reason, RuntimeInformation.RuntimeIdentifier, ExpectedAbi, actualAbi), refusal.Cause);
    }

    static void VerifyMachineRefusal(VulkanStartupRefusal refusal, VulkanBackendCreationRefusal reason, string requirement)
    {
        Assert.Equal(nameof(VulkanBackendCreationUnsupportedException), refusal.Family);
        Assert.Equal(reason, refusal.Reason);
        Assert.Equal(requirement, refusal.MissingRequirement);
        Assert.Equal("GpuBackendSelector.IsBackendSupported", refusal.Probe);
        Assert.Null(refusal.LoaderExceptionType);
        Assert.Null(refusal.DriverPackage);
    }
}
