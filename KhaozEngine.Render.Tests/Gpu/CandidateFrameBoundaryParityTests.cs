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
    public void IdlePresentLatchesCounterLossLikeTheControl()
    {
        var liveness = new DeviceLiveness();
        var loss = new VulkanDeviceLossLatch(liveness);
        using var control = new VulkanDeviceFixture(liveness: liveness, loss: loss);
        using var controlList = control.RecordedList();
        control.Device.Submit(controlList);
        control.Device.WaitForIdle();

        using var fixture = new VulkanWaitFixture();
        using var candidate = Assert.IsType<CppGpuDevice>(new CppVulkanProvider().CreateHeadless().Device);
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

        const string reason = "VK_ERROR_DEVICE_LOST at vkGetSemaphoreCounterValue";
        Assert.True(control.Device.Diagnostics.IsDeviceLost);
        Assert.Equal((reason, reason), (control.Device.Diagnostics.DeviceLossReason, candidate.Diagnostics.DeviceLossReason));

        candidate.Dispose();
        var close = new SmokeClose(false, new("close", "vkGetSemaphoreCounterValue", (int)Result.ErrorDeviceLost, "VulkanDeviceLost"));
        Assert.Equal(close, SmokeClose.Read(validationClosed: true, candidate));
        Assert.Equal(close, SmokeClose.Read(validationClosed: true, control.Device));
    }
}
