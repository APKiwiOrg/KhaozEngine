using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Render3D;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

[Collection("GpuBackendProvidersSerial")]
public sealed class CandidateScenePreflightTests
{
    [NativeFact]
    [Trait("VulkanFixture", "Required")]
    public void SceneRefusesTheCandidatesFixtureLimitedFragmentStorage()
    {
        using var fixture = new VulkanWaitFixture();
        fixture.LimitFragmentStorage();
        using var device = Assert.IsType<CppGpuDevice>(KhaozEngineVulkan.CreateCandidate().CreateHeadless().Device);

        var refusal = Assert.Throws<LitReceiverNotSupportedException>(() =>
            new Scene3D(device, new(null, GpuPixelFormat.R8G8B8A8UNorm)));

        Assert.Equal(LitReceiverRefusal.FragmentStorageBufferLimitInsufficient, refusal.Reason);
        Assert.Equal(3, refusal.RequiredCount);
        Assert.Equal(2, refusal.AvailableCount);
        Assert.Equal("maxPerStageDescriptorStorageBuffers", refusal.CapabilityName);
    }
}
