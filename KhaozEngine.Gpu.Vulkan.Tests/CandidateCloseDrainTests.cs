using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    [NativeTheory]
    [Trait("VulkanFixture", "Required")]
    [InlineData(false)]
    [InlineData(true)]
    public void CloseDrainWaitsOnlyForSubmittedCommands(bool pending)
    {
        using var device = Assert.IsType<CppGpuDevice>(Open());
        var drain = Assert.IsAssignableFrom<IGpuCloseDrain>(device);
        device.DrainForClose(0);

        using var commands = device.Factory.CreateCommandList();
        using var fence = device.Factory.CreateFence();
        commands.Begin();
        commands.End();
        device.Submit(commands, fence);
        if (pending)
        {
            var failure = Assert.Throws<VulkanResultException>(() => device.DrainForClose(0));
            Assert.Equal(VulkanResultRefusal.PresentationCloseInconclusive, failure.Reason);
            Assert.True(((IGpuCloseOutcome)failure).CloseInconclusive);
            Assert.Equal(device.Handle, failure.DeviceHandle);
            Assert.Equal("vkWaitSemaphores", failure.Call);
        }

        drain.DrainForClose();
        Assert.True(fence.Signaled);
        commands.Begin();
        commands.End();
        device.Submit(commands);
        device.WaitForIdle();
        AssertValidated(device);
    }

    [NativeFact]
    [Trait("VulkanFixture", "Required")]
    public void CloseDrainPreservesOrdinaryDeviceLoss()
    {
        using var fixture = new CandidateFixture();
        using var device = Assert.IsType<CppGpuDevice>(Open());
        var drain = Assert.IsAssignableFrom<IGpuCloseDrain>(device);
        drain.DrainForClose();
        using var commands = device.Factory.CreateCommandList();
        commands.Begin();
        commands.End();
        fixture.Invoke(CandidateFixture.Command.LoseNextSubmit);
        Assert.Throws<VulkanResultException>(() => device.Submit(commands));

        var failure = Assert.Throws<VulkanResultException>(drain.DrainForClose);
        Assert.Equal(VulkanResultRefusal.CandidateDeviceLost, failure.Reason);
        Assert.False(((IGpuCloseOutcome)failure).CloseInconclusive);
    }
}
