using System.Runtime.InteropServices;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

internal sealed unsafe partial class CandidateFixture
{
    internal enum EnumerationCase : byte { Ordinary, TwoStatistics, EmptyProperties, RetryLoss, ExcessFill, RetryStatisticLoss, ExcessStatisticFill }

    internal void SetEnumeration(EnumerationCase scenario)
        => ((delegate* unmanaged[Cdecl]<EnumerationCase, void>)NativeLibrary.GetExport(_library, "gpu_fixture_compiler_scenario"))(scenario);

    internal void FloatStatistic(double value)
        => ((delegate* unmanaged[Cdecl]<double, void>)NativeLibrary.GetExport(_library, "gpu_fixture_compiler_float"))(value);

    internal void LoseCompilerQuery(uint step)
        => ((delegate* unmanaged[Cdecl]<uint, void>)NativeLibrary.GetExport(_library, "gpu_fixture_compiler_loss"))(step);
}
