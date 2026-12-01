using System;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Gpu.Vulkan.Internal;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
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
