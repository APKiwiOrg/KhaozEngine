using KhaozEngine.Gpu;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    [NativeTheory]
    [Trait("VulkanFixture", "Required")]
    [InlineData("image")]
    [InlineData("subresource")]
    [InlineData("staging")]
    public void ACopyIntoStagingIsOrderedBeforeHostReads(string source)
    {
        using var fixture = new CandidateFixture();
        using var device = Open();
        using var from = CreateTexture(device,
            source == "staging" ? GpuTextureUsage.Staging : GpuTextureUsage.RenderTarget);
        using var staging = CreateTexture(device, GpuTextureUsage.Staging);
        using var commands = device.Factory.CreateCommandList();
        commands.Begin();
        fixture.Invoke(CandidateFixture.Command.ObserveReadbackCopy);
        if (source == "subresource")
            commands.CopyTextureSubresource(from, 0, 0, staging, 0, 0, from.Width, from.Height);
        else commands.CopyTexture(from, staging);
        commands.End();

        Assert.Equal(CandidateFixture.ReadbackCopy.HostOrdered, fixture.ReadbackCopyState());
        device.Submit(commands);
        device.WaitForIdle();
        AssertValidated(device);
    }

    [NativeFact]
    [Trait("VulkanFixture", "Required")]
    public void ANonCoherentStagingTextureIsInvalidatedBeforeItIsRead()
    {
        using var fixture = new CandidateFixture();
        fixture.Invoke(CandidateFixture.Command.HideCoherentMemory);
        try
        {
            using var device = Open();
            var readback = Assert.IsAssignableFrom<IGpuFencedReadback>(device);
            using var staging = CreateTexture(device, GpuTextureUsage.Staging);
            using var completion = device.Factory.CreateFence();
            using var commands = device.Factory.CreateCommandList();
            commands.Begin();
            commands.End();
            device.Submit(commands, completion);
            device.WaitForIdle();

            uint before = fixture.InvalidatedRanges();
            _ = readback.MapForRead(staging, completion);
            Assert.True(fixture.InvalidatedRanges() > before);
            device.Unmap(staging);
            AssertValidated(device);
        }
        finally
        {
            fixture.Invoke(CandidateFixture.Command.ShowCoherentMemory);
        }
    }
}
