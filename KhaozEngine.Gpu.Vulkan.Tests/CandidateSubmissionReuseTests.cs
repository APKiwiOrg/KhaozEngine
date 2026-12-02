using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    [NativeFact]
    [Trait("VulkanFixture", "Required")]
    public void InterleavedRecordingsKeepTheirDataAcrossListAndFenceReuse()
    {
        using var fixture = new CandidateFixture();
        using var device = Open();
        using var firstTarget = Staging(device);
        using var secondTarget = Staging(device);
        using var first = device.Factory.CreateCommandList();
        using var second = device.Factory.CreateCommandList();
        using var firstFence = device.Factory.CreateFence();
        using var secondFence = device.Factory.CreateFence();
        const uint secondData = 0x91a2c352;
        const uint replacement = 0x4a5036da;

        first.Begin();
        first.UpdateBuffer(firstTarget, 0, Data);
        second.Begin();
        second.UpdateBuffer(secondTarget, 0, secondData);
        first.End();
        device.Submit(first, firstFence);
        Assert.False(firstFence.Signaled);

        first.Begin();
        Assert.False(firstFence.Signaled);
        first.UpdateBuffer(firstTarget, 0, replacement);
        first.End();
        second.End();
        device.Submit(second, secondFence);

        device.WaitForIdle();
        Assert.Equal(Data, Read(device, firstTarget, firstFence));
        Assert.Equal(secondData, Read(device, secondTarget, secondFence));

        firstFence.Reset();
        Assert.False(firstFence.Signaled);
        device.Submit(first, firstFence);
        Assert.False(firstFence.Signaled);
        device.WaitForIdle();
        Assert.Equal(replacement, Read(device, firstTarget, firstFence));
        AssertValidated(device);
    }
}
