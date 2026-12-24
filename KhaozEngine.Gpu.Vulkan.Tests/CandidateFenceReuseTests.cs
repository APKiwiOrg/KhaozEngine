using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    [NativeFact]
    [Trait("VulkanFixture", "Required")]
    public void ResetPendingFenceTracksOnlyReplacementSubmission()
    {
        using var fixture = new CandidateFixture();
        using var device = Open();
        using var first = device.Factory.CreateCommandList();
        using var replacement = device.Factory.CreateCommandList();
        using var fence = device.Factory.CreateFence();

        first.Begin();
        first.End();
        device.Submit(first, fence);
        Assert.False(fence.Signaled);

        replacement.Begin();
        replacement.End();
        var armed = Assert.Throws<VulkanResultException>(() => device.Submit(replacement, fence));
        Assert.Equal(VulkanResultRefusal.CompletionFenceArmed, armed.Reason);
        Assert.Equal(nameof(IGpuDevice.Submit), armed.Call);
        fence.Reset();
        Assert.False(fence.Signaled);
        device.Submit(replacement, fence);

        Assert.Equal(0, fixture.CompleteFirstSubmission());
        Assert.False(fence.Signaled);
        device.WaitForIdle();
        Assert.True(fence.Signaled);
        AssertValidated(device);
    }
}
