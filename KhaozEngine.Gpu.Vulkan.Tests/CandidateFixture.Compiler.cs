using System;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu.Vulkan.Internal;
using Silk.NET.Vulkan;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

internal sealed unsafe partial class CandidateFixture : IVulkanPipelineExecutableApi
{
    internal enum EnumerationCase : byte { Ordinary, TwoStatistics, EmptyProperties, RetryLoss, ExcessFill, RetryStatisticLoss, ExcessStatisticFill }

    internal void SetEnumeration(EnumerationCase scenario)
        => ((delegate* unmanaged[Cdecl]<EnumerationCase, void>)NativeLibrary.GetExport(_library, "gpu_fixture_compiler_scenario"))(scenario);

    internal ulong? ControlPipeline { get; set; }
    ulong SourcePipeline(ulong pipeline) => pipeline == ControlPipeline ? CompilerPipeline : pipeline;

    internal ulong CompilerPipeline
        => ((delegate* unmanaged[Cdecl]<ulong>)NativeLibrary.GetExport(_library, "gpu_fixture_compiler_pipeline"))();

    internal void FloatStatistic(double value)
        => ((delegate* unmanaged[Cdecl]<double, void>)NativeLibrary.GetExport(_library, "gpu_fixture_compiler_float"))(value);

    internal void LoseCompilerQuery(uint step)
        => ((delegate* unmanaged[Cdecl]<uint, void>)NativeLibrary.GetExport(_library, "gpu_fixture_compiler_loss"))(step);

    public Result Properties(ulong pipeline, ref uint count, Span<PipelineExecutablePropertiesKHR> values)
    {
        var query = (delegate* unmanaged[Cdecl]<ulong, uint*, PipelineExecutablePropertiesKHR*, Result>)
            NativeLibrary.GetExport(_library, "gpu_fixture_compiler_properties");
        fixed (uint* size = &count)
        fixed (PipelineExecutablePropertiesKHR* rows = values)
            return query(SourcePipeline(pipeline), size, rows);
    }

    public Result Statistics(ulong pipeline, uint executable, ref uint count, Span<PipelineExecutableStatisticKHR> values)
    {
        var query = (delegate* unmanaged[Cdecl]<ulong, uint, uint*, PipelineExecutableStatisticKHR*, Result>)
            NativeLibrary.GetExport(_library, "gpu_fixture_compiler_statistics");
        fixed (uint* size = &count)
        fixed (PipelineExecutableStatisticKHR* rows = values)
            return query(SourcePipeline(pipeline), executable, size, rows);
    }
}
