using KhaozEngine.Gpu.Internal;
using KhaozEngine.Gpu.Vulkan;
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
    public void IdlePresentLatchesCounterLossLikeTheControl()
    {
        var liveness = new DeviceLiveness();
        var loss = new VulkanDeviceLossLatch(liveness);
        using var control = new VulkanDeviceFixture(liveness: liveness, loss: loss);
        using var controlList = control.RecordedList();
        control.Device.Submit(controlList);
        control.Device.WaitForIdle();

        using var fixture = new VulkanWaitFixture();
        using var candidate = Assert.IsType<CppGpuDevice>(KhaozEngineVulkan.CreateCandidate().CreateHeadless().Device);
        using var candidateList = candidate.Factory.CreateCommandList();
        candidateList.Begin();
        candidateList.End();
        candidate.Submit(candidateList);
        candidate.WaitForIdle();

        Assert.False(control.Device.Diagnostics.IsDeviceLost);
        Assert.False(candidate.Diagnostics.IsDeviceLost);
        control.Semaphore.OnRead = () => loss.Check(Result.ErrorDeviceLost, "vkGetSemaphoreCounterValue");
        fixture.LoseNextCounterRead();
        control.Device.Present();
        candidate.Present();

        Assert.True(control.Device.Diagnostics.IsDeviceLost);
        Assert.Equal(control.Device.Diagnostics.DeviceLossReason, candidate.Diagnostics.DeviceLossReason);

        candidate.Dispose();
        var close = SmokeClose.Read(validationClosed: true, candidate);
        Assert.False(close.Closed);
        Assert.Equal(SmokeClose.Read(validationClosed: true, control.Device), close);
    }
}
