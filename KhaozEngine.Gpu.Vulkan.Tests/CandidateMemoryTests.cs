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
        var actual = GpuMemoryTotals.Follow(candidate);
        Assert.Equal(GpuMemoryTotals.Follow(control), actual);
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
