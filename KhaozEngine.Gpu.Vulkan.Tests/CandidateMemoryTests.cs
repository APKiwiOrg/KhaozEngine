using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    [NativeFact]
    public void MemoryTotalsFollowEachResource()
    {
        using var device = Open();
        // A copy carries the depth aspect of D32FloatS8UInt alone, and payload counts what a copy carries.
        Assert.Equal(GpuMemoryTotals.Expected(depthTexelBytes: 4), GpuMemoryTotals.Follow(device));
        AssertValidated(device);
    }

    [NativeFact]
    [Trait("VulkanFixture", "Required")]
    public void MemoryTotalsOfALostDeviceAreInvalidWithAReason()
    {
        using var fixture = new CandidateFixture();
        using var device = Open();
        using var buffer = Staging(device);
        using var commands = device.Factory.CreateCommandList();
        commands.Begin();
        commands.End();
        fixture.Invoke(CandidateFixture.Command.LoseNextSubmit);
        device.Submit(commands);
        GpuMemoryTotals.AssertInvalid(device);
    }
}
