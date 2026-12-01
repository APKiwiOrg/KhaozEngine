using System;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Gpu.Vulkan.Internal;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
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
    public void FragmentStorageLimitMatchesTheControlOnThePinnedAdapter()
    {
        var controlProvider = new VulkanBackendProvider();
        var settings = controlProvider.ResolveHeadlessSettings(new(false, false));
        using var control = controlProvider.CreateHeadless(settings).Device;
        string adapter = Assert.IsAssignableFrom<IGpuDeviceDiagnosticConfiguration>(control)
            .DiagnosticConfiguration.AdapterKey;
        var candidateProvider = Assert.IsAssignableFrom<IGpuHeadlessDiagnosticProvider>(
            KhaozEngineVulkan.CreateCandidate());
        using var device = candidateProvider.CreateHeadless(settings.WithAdapter(adapter)).Device;
        Assert.Equal(control.Capabilities.MaxFragmentStorageBuffers, device.Capabilities.MaxFragmentStorageBuffers);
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
        var error = Assert.Throws<VulkanBackendCreationStateException>(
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

    [NativeFact]
    [Trait("VulkanFixture", "Required")]
    public void InstanceVersionFailureReportsTheDriverCallAndResult()
    {
        using var fixture = new CandidateFixture();
        var provider = KhaozEngineVulkan.CreateCandidate();
        fixture.Invoke(CandidateFixture.Command.FailInstanceVersion);
        var error = Assert.Throws<VulkanResultException>(() => provider.CreateHeadless());
        Assert.Equal(VulkanResultRefusal.NativeCallFailed, error.Reason);
        Assert.Equal("vkEnumerateInstanceVersion", error.Call);
        Assert.Equal(-3, error.ResultCode);
        Assert.Equal("VK_ERROR_INITIALIZATION_FAILED", error.ResultToken);

        using var device = provider.CreateHeadless().Device;
        AssertValidated(device);
    }

    [NativeFact]
    [Trait("VulkanFixture", "Required")]
    public void MissingInstanceVersionUsesTheMachineVersionFloor()
    {
        using var fixture = new CandidateFixture();
        var provider = KhaozEngineVulkan.CreateCandidate();
        fixture.Invoke(CandidateFixture.Command.OmitInstanceVersion);
        var error = Assert.Throws<VulkanBackendCreationUnsupportedException>(() => provider.CreateHeadless());
        Assert.Equal(VulkanBackendCreationRefusal.MachineUnsupported, error.Reason);
        Assert.Equal("A Vulkan 1.3 loader", error.MissingRequirement);
        Assert.Equal("GpuBackendSelector.IsBackendSupported", error.Probe);

        using var device = provider.CreateHeadless().Device;
        AssertValidated(device);
    }
}
