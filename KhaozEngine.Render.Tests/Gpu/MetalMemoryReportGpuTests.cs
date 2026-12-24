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
        Assert.Equal(GpuMemoryTotals.Follow(control), GpuMemoryTotals.Follow(candidate));
        var native = Assert.IsAssignableFrom<IGpuResourceMemoryDiagnostics>(candidate).ReadMemorySnapshot();
        var expected = Assert.IsAssignableFrom<IGpuResourceMemoryDiagnostics>(control).ReadMemorySnapshot();
        Assert.Equal(expected.UnifiedMemory, native.UnifiedMemory);
        Assert.Equal(expected.CommittedBytes.Source, native.CommittedBytes.Source);
    }
}
