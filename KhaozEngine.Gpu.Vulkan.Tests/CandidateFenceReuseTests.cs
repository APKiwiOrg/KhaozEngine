using System;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Gpu.Vulkan.Internal;
using KhaozEngine.Tests.Native;
using Silk.NET.Core.Loader;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    [NativeFact]
    [Trait("VulkanFixture", "Required")]
    public void ResetPendingFenceTracksOnlyReplacementSubmission() => CheckPendingFenceReset(candidate: true);

    [NativeFact]
    [Trait("VulkanFixture", "Required")]
    public void ControlResetPendingFenceTracksOnlyReplacementSubmission() => CheckPendingFenceReset(candidate: false);

    static void CheckPendingFenceReset(bool candidate)
    {
        var resolver = Assert.IsAssignableFrom<DefaultPathResolver>(PathResolver.Default);
        var original = resolver.Resolvers;
        using var fixture = new CandidateFixture();
        try
        {
            if (!candidate)
            {
                fixture.Invoke(CandidateFixture.Command.EnableLegacyDispatch);
                PointSilkAt(FixturePath("KHAOZ_NATIVE_VULKAN_LOADER"));
            }
            using var device = candidate ? Open() : new VulkanBackendProvider().CreateHeadless().Device;
            using var first = device.Factory.CreateCommandList();
            using var replacement = device.Factory.CreateCommandList();
            using var fence = device.Factory.CreateFence();

            first.Begin();
            first.End();
            device.Submit(first, fence);
            Assert.False(fence.Signaled);

            replacement.Begin();
            replacement.End();
            var armed = Assert.ThrowsAny<InvalidOperationException>(() => device.Submit(replacement, fence));
            if (candidate)
            {
                var typed = Assert.IsType<VulkanResultException>(armed);
                Assert.Equal(VulkanResultRefusal.CompletionFenceArmed, typed.Reason);
                Assert.Equal(nameof(IGpuDevice.Submit), typed.Call);
            }
            fence.Reset();
            Assert.False(fence.Signaled);
            device.Submit(replacement, fence);

            Assert.Equal(0, fixture.CompleteFirstSubmission());
            Assert.False(fence.Signaled);
            device.WaitForIdle();
            Assert.True(fence.Signaled);
            AssertProviderValidated(device, candidate);
        }
        finally
        {
            if (!candidate) fixture.Invoke(CandidateFixture.Command.DisableLegacyDispatch);
            resolver.Resolvers = original;
        }
    }

    static void AssertProviderValidated(IGpuDevice device, bool candidate)
    {
        if (candidate)
        {
            AssertValidated(device);
            return;
        }

        var pump = Assert.IsType<VulkanGpuDevice>(device).EnabledValidationPump;
        Assert.NotNull(pump);
        Assert.Equal(0, pump.ErrorCount);
    }
}
