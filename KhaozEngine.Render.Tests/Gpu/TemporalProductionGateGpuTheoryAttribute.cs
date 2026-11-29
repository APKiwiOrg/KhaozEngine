using KhaozEngine.Gpu.TestKit;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

/// <summary>A GPU theory that skips while the environment selects a diagnostic fine gate instead of the shipped one.</summary>
public sealed class TemporalProductionGateGpuTheoryAttribute : TheoryAttribute
{
    public TemporalProductionGateGpuTheoryAttribute()
    {
        Skip = GpuTestGate.SkipReason();
        if (Skip is null && TemporalDetailGateVariants.Selected != TemporalDetailGate.Production)
            Skip = $"The diagnostic gate {TemporalDetailGateVariants.Selected} would rewrite only the shipped view.";
    }
}
