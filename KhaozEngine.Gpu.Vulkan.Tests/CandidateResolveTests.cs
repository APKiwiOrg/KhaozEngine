using KhaozEngine.Gpu;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    [NativeTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ResolveRefusesASingleSampleSourceWithTheTransferShape(bool preserveSource)
    {
        using var device = Open();
        var description = new GpuTextureDescription(8, 8, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget);
        using var source = device.Factory.CreateTexture(description);
        using var destination = device.Factory.CreateTexture(description);
        using var commands = device.Factory.CreateCommandList();
        commands.Begin();
        var refusal = Assert.Throws<GpuTextureTransferArgumentException>(() =>
        {
            if (preserveSource)
                commands.ResolveTexture(source, destination, preserveSource: true);
            else
                commands.ResolveTexture(source, destination);
        });
        Assert.Equal(GpuTextureTransferRefusal.ResolveShapeMismatch, refusal.Reason);
        Assert.Equal(source.SampleCount, refusal.SourceSampleCount);
        Assert.Equal(destination.SampleCount, refusal.DestinationSampleCount);
        commands.End();
    }
}
