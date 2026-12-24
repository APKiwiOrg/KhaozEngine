using System;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan.Internal;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    [NativeFact]
    public void MemoryTotalsFollowEachResourceLikeTheControl()
    {
        using var candidate = Open();
        using var control = new VulkanBackendProvider().CreateHeadless().Device;
        // A copy carries the depth aspect of D32FloatS8UInt alone, and payload counts what a copy carries.
        var expected = GpuMemoryTotals.Expected(depthTexelBytes: 4);
        Assert.Equal(expected, GpuMemoryTotals.Follow(control));
        Assert.Equal(expected, GpuMemoryTotals.Follow(candidate));
        AssertValidated(candidate);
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
