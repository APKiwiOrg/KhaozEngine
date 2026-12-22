using System;
using System.Collections.Generic;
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
    [Trait("VulkanFixture", "Window")]
    [InlineData("llvmpipe", "llvmpipe")]
    [InlineData("0", "SwiftShader")]
    public Task ManagedMixedSoftwareAdapterSelection(string request, string expectedAdapter)
        => NativeTestProcess.Run(typeof(CandidateTests).Assembly,
            new Dictionary<string, string?> { [VulkanPhysicalDeviceSelection.EnvVarName] = request },
            FixturePath("KE_GPU_WINDOW_FIXTURE_LIBRARY"), "window-mixed-adapter-fixture", expectedAdapter);

    [NativeTheory]
    [InlineData("0")]
    [InlineData("discrete")]
    [InlineData("integrated")]
    [InlineData("cpu")]
    public void CandidateAcceptsTheSharedAdapterSelector(string selector)
    {
        var provider = KhaozEngineVulkan.CreateCandidate();
        string? previous = Environment.GetEnvironmentVariable(VulkanPhysicalDeviceSelection.EnvVarName);
        try
        {
            Environment.SetEnvironmentVariable(VulkanPhysicalDeviceSelection.EnvVarName, selector);
            using var device = provider.CreateHeadless().Device;
            Assert.NotEmpty(device.Capabilities.DeviceName);
            AssertValidated(device);
        }
        finally
        {
            Environment.SetEnvironmentVariable(VulkanPhysicalDeviceSelection.EnvVarName, previous);
        }
    }

    [NativeFact]
    public void ImplementedCapabilitiesMatchTheControlOnThePinnedAdapter()
    {
        var controlProvider = new VulkanBackendProvider();
        var settings = controlProvider.ResolveHeadlessSettings(new(false, false));
        using var control = controlProvider.CreateHeadless(settings).Device;
        string adapter = Assert.IsAssignableFrom<IGpuDeviceDiagnosticConfiguration>(control)
            .DiagnosticConfiguration.AdapterKey;
        var candidateProvider = Assert.IsAssignableFrom<IGpuHeadlessDiagnosticProvider>(
            KhaozEngineVulkan.CreateCandidate());
        using var device = candidateProvider.CreateHeadless(settings.WithAdapter(adapter)).Device;
        var expected = control.Capabilities;
        var actual = device.Capabilities;
        Assert.Multiple(
            () => Assert.Equal(expected.DeviceName, actual.DeviceName),
            () => Assert.Equal(expected.ClipSpaceYInverted, actual.ClipSpaceYInverted),
            () => Assert.Equal(expected.DepthRangeZeroToOne, actual.DepthRangeZeroToOne),
            () => Assert.Equal(expected.SamplerAnisotropy, actual.SamplerAnisotropy),
            () => Assert.Equal(PinnedVulkanSamplerSupport.Read(adapter,
                Assert.IsType<VulkanHeadlessDiagnosticSettings>(settings).Validation), actual.SamplerLodBias),
            () => Assert.Equal(expected.SupportsCompletionFences, actual.SupportsCompletionFences),
            () => Assert.Equal(expected.SupportsCompute, actual.SupportsCompute),
            () => Assert.Equal(expected.SupportsTimestamps, actual.SupportsTimestamps),
            () => Assert.Equal(expected.SupportsShaderFloatControls, actual.SupportsShaderFloatControls),
            () => Assert.Equal(expected.MaxColorAttachments, actual.MaxColorAttachments),
            () => Assert.Equal(expected.SupportsShadowMaps, actual.SupportsShadowMaps),
            () => Assert.Equal(expected.SupportedMsaaSampleCounts, actual.SupportedMsaaSampleCounts),
            () => Assert.Equal(expected.MaxRenderTexture2DDimension, actual.MaxRenderTexture2DDimension),
            () => Assert.Equal(expected.MaxFragmentStorageBuffers, actual.MaxFragmentStorageBuffers),
            () => Assert.Equal(expected.MaxStorageBufferRangeBytes, actual.MaxStorageBufferRangeBytes));
        AssertValidated(device);
    }

    [NativeTheory]
    [Trait("VulkanFixture", "Required")]
    [InlineData(true)]
    [InlineData(false)]
    public void PortabilitySamplerLodBiasFollowsTheAdvertisedFeature(bool supported)
    {
        using var fixture = new CandidateFixture();
        fixture.Invoke(supported ? CandidateFixture.Command.PortabilityBiasOn : CandidateFixture.Command.PortabilityBiasOff);
        using var device = Open();
        Assert.Equal(supported, device.Capabilities.SamplerLodBias);
        var description = new GpuSamplerDescription(GpuSamplerFilter.MinLinearMagLinearMipLinear, mipLodBias: 1);
        using var sampler = device.Factory.CreateSampler(description);
        Assert.Equal(supported ? description.MipLodBias : 0f, fixture.SamplerLodBias());
        AssertValidated(device);
    }

    [NativeFact]
    [Trait("VulkanFixture", "Required")]
    public void FixtureReportsTheBelowThreeFragmentStorageLimit()
    {
        using var fixture = new VulkanWaitFixture();
        fixture.LimitFragmentStorage();
        using var device = Open();
        Assert.Equal(2, device.Capabilities.MaxFragmentStorageBuffers);
        AssertValidated(device);
    }

    [NativeFact]
    public void RefusedPinnedAdapterCarriesItsKey()
    {
        var provider = Assert.IsAssignableFrom<IGpuHeadlessDiagnosticProvider>(KhaozEngineVulkan.CreateCandidate());
        var settings = provider.ResolveHeadlessSettings(new(false, false));
        const string unavailable = "uuid:00000000000000000000000000000000";
        VulkanBackendCreationStateException error;
        using (VulkanTestAudit.Enter(VulkanTestPurpose.ExpectedCreationRefusal))
            error = Assert.Throws<VulkanBackendCreationStateException>(
                () => provider.CreateHeadless(settings.WithAdapter(unavailable)));
        Assert.Equal(VulkanBackendCreationRefusal.PinnedAdapterUnavailable, error.Reason);
        Assert.Equal(unavailable, error.AdapterKey);

        using var device = provider.CreateHeadless(settings).Device;
        AssertValidated(device);
    }

    [NativeFact]
    [Trait("VulkanFixture", "Required")]
    public void ZeroEnumeratedDevicesCarryTheCount()
    {
        using var fixture = new CandidateFixture();
        var provider = KhaozEngineVulkan.CreateCandidate();
        fixture.Invoke(CandidateFixture.Command.NoDevices);
        var error = Assert.Throws<VulkanBackendCreationStateException>(() => provider.CreateHeadless());
        Assert.Equal(VulkanBackendCreationRefusal.PhysicalDevicesMissing, error.Reason);
        Assert.Equal(0u, error.PhysicalDeviceCount);

        using var device = provider.CreateHeadless().Device;
        AssertValidated(device);
    }

    [NativeFact]
    [Trait("VulkanFixture", "Required")]
    public void IneligibleDevicesCarryTheCandidateDiagnostics()
    {
        using var fixture = new CandidateFixture();
        var provider = KhaozEngineVulkan.CreateCandidate();
        fixture.Invoke(CandidateFixture.Command.RejectAdapters);
        var error = Assert.Throws<VulkanBackendCreationStateException>(() => provider.CreateHeadless());
        Assert.Equal(VulkanBackendCreationRefusal.EligibleDeviceMissing, error.Reason);
        var names = Assert.IsAssignableFrom<System.Collections.Generic.IReadOnlyList<string>>(error.CandidateNames);
        var rejections = Assert.IsAssignableFrom<System.Collections.Generic.IReadOnlyList<string?>>(error.CandidateRejections);
        Assert.NotEmpty(names);
        Assert.Equal(names.Count, error.CandidateCount);
        Assert.Equal(names.Count, rejections.Count);
        Assert.All(rejections, rejection => Assert.NotNull(rejection));

        using var device = provider.CreateHeadless().Device;
        Assert.Contains(device.Capabilities.DeviceName, names);
        AssertValidated(device);
    }

    [NativeFact]
    [Trait("VulkanFixture", "Required")]
    public void DeviceCreationFailureReportsTheDriverCallAndResult()
    {
        using var fixture = new CandidateFixture();
        var provider = KhaozEngineVulkan.CreateCandidate();
        fixture.Invoke(CandidateFixture.Command.FailNextDeviceCreation);
        var error = Assert.Throws<VulkanResultException>(() => provider.CreateHeadless());
        Assert.Equal(VulkanResultRefusal.NativeCallFailed, error.Reason);
        Assert.Equal("vkCreateDevice", error.Call);
        Assert.Equal(-3, error.ResultCode);
        Assert.Equal("VK_ERROR_INITIALIZATION_FAILED", error.ResultToken);

        using var device = provider.CreateHeadless().Device;
        AssertValidated(device);
    }
}
