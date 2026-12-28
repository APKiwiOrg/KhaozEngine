using KhaozEngine.Gpu.Internal;
using KhaozEngine.Gpu.Vulkan.Internal;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Probes.VulkanWindow;
using KhaozEngine.Tests.Native;
using Silk.NET.Vulkan;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

[Collection("GpuBackendProvidersSerial")]
public sealed class CandidateFrameBoundaryParityTests
{
    [NativeFact]
    [Trait("VulkanFixture", "Required")]
    public void IdlePresentLatchesCounterLoss()
    {
        using var fixture = new VulkanWaitFixture();
        using var candidate = Assert.IsType<CppGpuDevice>(new CppVulkanProvider().CreateHeadless().Device);
        using var candidateList = candidate.Factory.CreateCommandList();
        candidateList.Begin();
        candidateList.End();
        candidate.Submit(candidateList);
        candidate.WaitForIdle();

        Assert.False(candidate.Diagnostics.IsDeviceLost);
        fixture.LoseNextCounterRead();
        candidate.Present();

        Assert.Equal("VK_ERROR_DEVICE_LOST at vkGetSemaphoreCounterValue", candidate.Diagnostics.DeviceLossReason);

        candidate.Dispose();
        Assert.Equal(new SmokeClose(false, new("close", "vkGetSemaphoreCounterValue", (int)Result.ErrorDeviceLost, "VulkanDeviceLost")),
            SmokeClose.Read(validationClosed: true, candidate));
    }
}
