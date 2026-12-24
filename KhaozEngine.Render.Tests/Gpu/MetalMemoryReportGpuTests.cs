using System;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
public sealed class MetalMemoryReportGpuTests
{
    [MetalCandidateFact]
    public void MemoryTotalsFollowEachResource()
    {
        using IGpuDevice device = MetalTestProvider.CreateHeadless();
        // The packed upload layout of D32FloatS8UInt keeps the stencil byte beside the depth.
        Assert.Equal(GpuMemoryTotals.Expected(depthTexelBytes: 5), GpuMemoryTotals.Follow(device));
        var snapshot = Assert.IsAssignableFrom<IGpuResourceMemoryDiagnostics>(device).ReadMemorySnapshot();
        Assert.StartsWith("MTLDevice.currentAllocatedSize,", snapshot.CommittedBytes.Source, StringComparison.Ordinal);
        // Every Apple silicon GPU shares its memory with the CPU. An Intel Mac can have either kind.
        if (RuntimeInformation.ProcessArchitecture == Architecture.Arm64) Assert.True(snapshot.UnifiedMemory);
    }
}
