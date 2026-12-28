using System;
using System.Runtime.Versioning;
using KhaozEngine.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
public sealed class MetalMemoryReportGpuTests
{
    [MetalCandidateFact]
    [SupportedOSPlatform("macos")]
    public void MemoryTotalsFollowEachResource()
    {
        using IGpuDevice device = MetalTestProvider.CreateHeadless();
        // The packed upload layout of D32FloatS8UInt keeps the stencil byte beside the depth.
        Assert.Equal(GpuMemoryTotals.Expected(depthTexelBytes: 5), GpuMemoryTotals.Follow(device));
        var snapshot = Assert.IsAssignableFrom<IGpuResourceMemoryDiagnostics>(device).ReadMemorySnapshot();
        Assert.StartsWith("MTLDevice.currentAllocatedSize,", snapshot.CommittedBytes.Source, StringComparison.Ordinal);
        Assert.Equal(PinnedMetalAdapter.SharesMemoryWithTheCpu(), snapshot.UnifiedMemory);
    }
}
