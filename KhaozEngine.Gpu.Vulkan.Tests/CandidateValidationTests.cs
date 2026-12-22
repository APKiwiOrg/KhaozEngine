using System;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Qualification;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Gpu.Vulkan.Internal;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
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
        var provider = Assert.IsAssignableFrom<IGpuHeadlessDiagnosticProvider>(KhaozEngineVulkan.CreateCandidate());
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
        var provider = Assert.IsAssignableFrom<IGpuHeadlessDiagnosticProvider>(KhaozEngineVulkan.CreateCandidate());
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
        var provider = KhaozEngineVulkan.CreateCandidate();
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
