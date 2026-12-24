using System;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
public sealed class MetalMemoryReportGpuTests
{
    [MetalCandidateFact]
    public void MemoryTotalsFollowEachResourceLikeTheControl()
    {
        using IGpuDevice candidate = MetalTestProvider.CreateHeadless();
        using var withoutObservation = MetalDeviceObservation.Use(null);
        using IGpuDevice control = new MetalBackendProvider().CreateHeadless().Device;
        // The packed upload layout of D32FloatS8UInt keeps the stencil byte beside the depth.
        var totals = GpuMemoryTotals.Expected(depthTexelBytes: 5);
        Assert.Equal(totals, GpuMemoryTotals.Follow(control));
        Assert.Equal(totals, GpuMemoryTotals.Follow(candidate));
        var native = Assert.IsAssignableFrom<IGpuResourceMemoryDiagnostics>(candidate).ReadMemorySnapshot();
        var expected = Assert.IsAssignableFrom<IGpuResourceMemoryDiagnostics>(control).ReadMemorySnapshot();
        Assert.Equal(expected.UnifiedMemory, native.UnifiedMemory);
        Assert.Equal(expected.CommittedBytes.Source, native.CommittedBytes.Source);
        Assert.StartsWith("MTLDevice.currentAllocatedSize,", native.CommittedBytes.Source, StringComparison.Ordinal);
        // Every Apple silicon GPU shares its memory with the CPU. An Intel Mac can have either kind.
        if (RuntimeInformation.ProcessArchitecture == Architecture.Arm64) Assert.True(native.UnifiedMemory);
    }
}
