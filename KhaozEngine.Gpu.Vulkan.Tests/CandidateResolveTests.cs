using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    [NativeTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ResolveRefusalIdentifiesTheFeatureAndDevice(bool preserveSource)
    {
        using var device = Open();
        var description = new GpuTextureDescription(8, 8, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget);
        using var source = device.Factory.CreateTexture(description);
        using var destination = device.Factory.CreateTexture(description);
        using var commands = device.Factory.CreateCommandList();
        commands.Begin();
        var refusal = Assert.Throws<VulkanFeatureException>(() =>
        {
            if (preserveSource)
                commands.ResolveTexture(source, destination, preserveSource: true);
            else
                commands.ResolveTexture(source, destination);
        });
        Assert.Equal(VulkanFeatureRefusal.CandidateFeatureUnavailable, refusal.Reason);
        Assert.Equal(nameof(IGpuCommandList.ResolveTexture), refusal.FeatureName);
        Assert.Equal(device.Capabilities.DeviceName, refusal.DeviceName);
        commands.End();
    }
}
