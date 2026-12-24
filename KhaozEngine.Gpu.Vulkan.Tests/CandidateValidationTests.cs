using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using KhaozEngine.Diagnostics;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Qualification;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Gpu.Vulkan.Internal;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    [NativeFact]
    [Trait("VulkanFixture", "Required")]
    public void QualificationReportsValidationErrorDrainedDuringClose()
    {
        using var fixture = new CandidateFixture();
        IGpuHeadlessDiagnosticProvider provider = new CppVulkanProvider();
        var settings = Assert.IsType<CppVulkanDiagnosticSettings>(provider.ResolveHeadlessSettings(new(false, false)));
        using var device = provider.CreateHeadless(settings with
        {
            Startup = settings.Startup with { Validation = VulkanValidationMode.On },
        }).Device;
        var live = StartupValidation.Read(device);
        Assert.True(live.ApiArmed);
        Assert.Equal(0u, live.ErrorCount);

        fixture.Invoke(CandidateFixture.Command.ReportValidationError);
        device.Dispose();
        var final = live.AfterClose(device);
        Assert.True(final.ApiArmed);
        Assert.Equal(1u, final.ErrorCount);
        Assert.False(final.MeetsRequest);
    }

    [NativeTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OnlyCiRefusesAMissingValidationLayer(bool ci)
    {
        var layers = Directory.CreateTempSubdirectory("ke-no-vulkan-layers-");
        try
        {
            await NativeTestProcess.Run(typeof(CandidateTests).Assembly, new Dictionary<string, string?>
            {
                ["CI"] = ci ? "true" : null,
                [VulkanValidation.EnvVarName] = "on",
                ["VK_LAYER_PATH"] = layers.FullName,
                ["VK_ADD_LAYER_PATH"] = null,
                ["KHAOZ_NATIVE_VULKAN_LOADER"] = Environment.GetEnvironmentVariable("KE_GPU_FIXTURE_SYSTEM_LOADER"),
            }, null, "missing-validation-layer", ci ? "ci" : "outside-ci");
        }
        finally { layers.Delete(); }
    }

    static unsafe int VerifyMissingValidationLayer(bool ci)
    {
        // An elevated loader ignores VK_LAYER_PATH and finds a layer from the registry.
        if (OperatingSystem.IsWindows() && Environment.IsPrivilegedProcess) WindowsIntegrityLevel.LowerToMedium();
        var request = new GpuWindowedDeviceRequest(new(GpuWindowKind.Wayland, 7, 9), 320, 240, true);
        List<(VulkanValidationMode Mode, bool Sink)> opened = [];
        var provider = new CppVulkanProvider(createWindow: (window, device, refusal) =>
        {
            ref var startup = ref window->startup.legacy;
            opened.Add(((VulkanValidationMode)startup.validation, startup.validation_sink != null));
            if (opened.Count == 1)
                return KhaozNative.khaoz_gpu_device_create_v2(&window->startup, device, refusal);
            *refusal = new() { reason = (uint)khaoz_gpu_reason.KHAOZ_GPU_REASON_WINDOW_THREAD };
            return (int)khaoz_status_code.KHAOZ_ERROR_WRONG_OWNER;
        });
        if (ci)
        {
            Assert.Equal(VulkanValidationRefusal.MessengerUnavailable,
                Assert.Throws<VulkanValidationException>(() => provider.CreateHeadless()).Reason);
            Assert.Equal(VulkanValidationRefusal.MessengerUnavailable,
                Assert.Throws<VulkanValidationException>(() => provider.CreateForWindow(request)).Reason);
            return 0;
        }

        using (var log = new LogCapture())
        {
            using var device = Assert.IsType<CppGpuDevice>(provider.CreateHeadless().Device);
            Assert.Equal(1, log.Count(LogLevel.Warn));
            Assert.False(device.ValidationState.Armed);
            Assert.False(device.DiagnosticConfiguration.ValidationEnabled);
            Assert.False(StartupValidation.Read(device).MeetsRequest);
        }

        using var windowed = new LogCapture();
        var second = Assert.Throws<VulkanBackendCreationUnsupportedException>(() => provider.CreateForWindow(request));
        Assert.Equal(VulkanBackendCreationRefusal.WindowOwnerThreadRequired, second.Reason);
        Assert.Equal([(VulkanValidationMode.On, true), (VulkanValidationMode.Off, false)], opened);
        Assert.Equal(1, windowed.Count(LogLevel.Warn));
        return 0;
    }

    [NativeTheory]
    [InlineData(VulkanFramesInFlight.EnvVarName, "2", 0, 0)]
    [InlineData(VulkanFramesInFlight.EnvVarName, "99", 1, 1)]
    [InlineData(VulkanAcquire.EnvVarName, "stall", 0, 1)]
    [InlineData(VulkanAcquire.EnvVarName, "blocking", 0, 1)]
    public void AnUnusableSettingWarnsOnceWhereItIsRead(string variable, string value, int headless, int windowed)
    {
        string? previous = Environment.GetEnvironmentVariable(variable);
        Environment.SetEnvironmentVariable(variable, null);
        try
        {
            var expected = OpenAndCountWarnings();
            Environment.SetEnvironmentVariable(variable, value);
            using (var probe = new LogCapture())
            {
                Assert.True(new CppVulkanProvider().IsSupported());
                Assert.Empty(probe.Entries);
            }
            Assert.Equal((expected.Headless + headless, expected.Windowed + windowed), OpenAndCountWarnings());
        }
        finally { Environment.SetEnvironmentVariable(variable, previous); }
    }

    static unsafe (int Headless, int Windowed) OpenAndCountWarnings()
    {
        // The native window open is replaced by a refusal, so no window appears.
        var provider = new CppVulkanProvider(createWindow: (_, _, refusal) =>
        {
            *refusal = new() { reason = (uint)khaoz_gpu_reason.KHAOZ_GPU_REASON_WINDOW_THREAD };
            return (int)khaoz_status_code.KHAOZ_ERROR_WRONG_OWNER;
        });
        int headless;
        using (var log = new LogCapture())
        {
            provider.CreateHeadless().Device.Dispose();
            headless = log.Count(LogLevel.Warn, nameof(CppVulkanProvider));
        }

        using var audit = VulkanTestAudit.Enter(VulkanTestPurpose.ExpectedCreationRefusal);
        using var windowed = new LogCapture();
        Assert.Throws<VulkanBackendCreationUnsupportedException>(() =>
            provider.CreateForWindow(new(new(GpuWindowKind.Wayland, 7, 9), 320, 240, true)));
        return (headless, windowed.Count(LogLevel.Warn, nameof(CppVulkanProvider)));
    }

    [NativeTheory]
    [InlineData("off", 1)]
    [InlineData("on", 2)]
    public void OrdinaryCreationReportsItsDepthAndItsArmedValidation(string mode, int lines)
    {
        string? previous = Environment.GetEnvironmentVariable(VulkanValidation.EnvVarName);
        Environment.SetEnvironmentVariable(VulkanValidation.EnvVarName, mode);
        try
        {
            using var audit = VulkanTestAudit.Enter(VulkanTestPurpose.ValidationFixture);
            using var log = new LogCapture();
            using var device = new CppVulkanProvider().CreateHeadless().Device;
            Assert.Equal(lines, log.Count(LogLevel.Info, nameof(CppVulkanProvider)));
        }
        finally { Environment.SetEnvironmentVariable(VulkanValidation.EnvVarName, previous); }
    }

    [NativeFact]
    public unsafe void AnInstalledValidationLayerThatFailsIsStillRefused()
    {
        var provider = new CppVulkanProvider(createWindow: (window, _, refusal) =>
        {
            bool validated = window->startup.legacy.validation_sink != null;
            *refusal = new()
            {
                reason = (uint)(validated ? khaoz_gpu_reason.KHAOZ_GPU_REASON_VALIDATION
                    : khaoz_gpu_reason.KHAOZ_GPU_REASON_WINDOW_THREAD),
            };
            return (int)khaoz_status_code.KHAOZ_ERROR_UNSUPPORTED;
        });
        var (ci, mode) = (Environment.GetEnvironmentVariable("CI"), Environment.GetEnvironmentVariable(VulkanValidation.EnvVarName));
        try
        {
            Environment.SetEnvironmentVariable("CI", null);
            Environment.SetEnvironmentVariable(VulkanValidation.EnvVarName, "on");
            using var audit = VulkanTestAudit.Enter(VulkanTestPurpose.ExpectedCreationRefusal);
            var refusal = Assert.Throws<VulkanValidationException>(() =>
                provider.CreateForWindow(new(new(GpuWindowKind.Wayland, 7, 9), 320, 240, true)));
            Assert.Equal(VulkanValidationRefusal.MessengerUnavailable, refusal.Reason);
        }
        finally
        {
            Environment.SetEnvironmentVariable("CI", ci);
            Environment.SetEnvironmentVariable(VulkanValidation.EnvVarName, mode);
        }
    }

    [NativeFact]
    public void ControlTimestampHostWaitSurfacesLatchedStrictValidation()
    {
        using var audit = VulkanTestAudit.Enter(VulkanTestPurpose.ExpectedValidationError);
        var provider = new VulkanBackendProvider();
        var settings = Assert.IsType<VulkanHeadlessDiagnosticSettings>(provider.ResolveHeadlessSettings(new(false, false)));
        using var device = Assert.IsType<VulkanGpuDevice>(
            provider.CreateHeadless(settings with { Validation = VulkanValidationMode.Strict }).Device);
        var pump = Assert.IsType<VulkanValidationPump>(device.EnabledValidationPump);
        pump.Report(new(VulkanValidationSeverity.Error, 42, "timestamp-validation", "Timestamp work failed validation."));
        var error = Assert.Throws<VulkanValidationException>(device.WaitForHostTimestampAvailability);
        Assert.Equal(VulkanValidationRefusal.StrictErrorLatched, error.Reason);
        Assert.Equal(nameof(IGpuDevice.WaitForIdle), error.Site);
        Assert.Equal(42, error.MessageId);
        Assert.Equal("timestamp-validation", error.MessageIdName);
    }

    [NativeFact]
    [Trait("VulkanFixture", "Required")]
    public void FrozenDiagnosticsKeepSyncValidationAfterTheEnvironmentChanges()
    {
        using var fixture = new CandidateFixture();
        IGpuHeadlessDiagnosticProvider provider = new CppVulkanProvider();
        string? previous = Environment.GetEnvironmentVariable(VulkanValidation.EnvVarName);
        try
        {
            Environment.SetEnvironmentVariable(VulkanValidation.EnvVarName, "sync");
            var settings = provider.ResolveHeadlessSettings(new(true, false));
            Environment.SetEnvironmentVariable(VulkanValidation.EnvVarName, "off");
            fixture.Invoke(CandidateFixture.Command.RequireSyncValidation);
            using var device = provider.CreateHeadless(settings).Device;
            var configuration = Assert.IsAssignableFrom<IGpuDeviceDiagnosticConfiguration>(device).DiagnosticConfiguration;
            Assert.True(configuration.ValidationEnabled);
            Assert.True(configuration.Requested.CompilerMetadata);
            AssertValidated(device);
        }
        finally
        {
            Environment.SetEnvironmentVariable(VulkanValidation.EnvVarName, previous);
        }
    }

    [NativeTheory]
    [Trait("VulkanFixture", "Required")]
    [InlineData("off")]
    [InlineData("on")]
    [InlineData("sync")]
    [InlineData("strict")]
    public void ValidationModesControlLayerFeaturesAndStrictDiagnostics(string mode)
    {
        var provider = new CppVulkanProvider();
        using var fixture = new CandidateFixture();
        if (mode == "off") fixture.Invoke(CandidateFixture.Command.RequireValidationOff);
        if (mode == "sync") fixture.Invoke(CandidateFixture.Command.RequireSyncValidation);

        CppGpuDevice OpenWithValidation()
        {
            string? previous = Environment.GetEnvironmentVariable(VulkanValidation.EnvVarName);
            try
            {
                Environment.SetEnvironmentVariable(VulkanValidation.EnvVarName, mode);
                return Assert.IsType<CppGpuDevice>(provider.CreateHeadless().Device);
            }
            finally
            {
                Environment.SetEnvironmentVariable(VulkanValidation.EnvVarName, previous);
            }
        }

        using var device = OpenWithValidation();
        Assert.Equal(mode != "off", device.ValidationState.Armed);

        if (mode != "off") fixture.Invoke(CandidateFixture.Command.ReportValidationError);
        if (mode == "strict")
        {
            var error = Assert.Throws<VulkanValidationException>(device.WaitForIdle);
            Assert.Equal(VulkanValidationRefusal.StrictErrorLatched, error.Reason);
            Assert.Equal(nameof(IGpuDevice.WaitForIdle), error.Site);
            Assert.Equal(42, error.MessageId);
            Assert.Equal("KE-fixture-message", error.MessageIdName);
            Assert.Contains("The GPU fixture emitted a validation error.", error.Diagnostic);
        }
        else
        {
            device.WaitForIdle();
        }

        uint expectedErrors = mode == "off" ? 0u : 1u;
        Assert.Equal(expectedErrors, device.ValidationState.Errors);
        device.Dispose();
        Assert.Equal(expectedErrors, device.ValidationState.Errors);
    }
}
