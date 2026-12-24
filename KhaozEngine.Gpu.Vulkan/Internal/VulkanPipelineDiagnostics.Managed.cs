using System;
using System.Threading;
using KhaozEngine.Gpu.Internal;
using Silk.NET.Vulkan;

namespace KhaozEngine.Gpu.Vulkan.Internal;

internal interface IVulkanPipelineDiagnosticsSource
{
    VulkanPipelineDiagnostics? Diagnostics { get; }
}

internal sealed partial class VulkanPipelineDiagnostics
{
    Action? _requireOwner;
    internal bool HasExecutableApi => _api is not null;
    internal bool StatisticsSupported => _extension && _feature;

    internal PipelineCreateFlags CaptureFlags => _requested && _extension && _feature
        ? PipelineCreateFlags.CreateCaptureStatisticsBitKhr : 0;
    internal void BindOwner(Action requireOwner) => _requireOwner = requireOwner;
    internal void Bind(IVulkanPipelineExecutableApi api) => _api = api;

    internal GpuPipelineCompilerReport Read(ulong pipeline, PipelineCreateFlags flags, VulkanPipelineIdentity identity,
        GpuPipelineConstructionIdentity? construction = null)
    {
        var witness = construction ?? Construction(identity, flags);
        if (pipeline != 0 && _failure is null && !_requested)
            return new(witness, GpuDiagnosticStatus.Unsupported, "Pipeline diagnostics were not requested on this device.", []);
        return Read(pipeline, flags, identity, MaximumRequest, _ => { }, default, witness).Report;
    }

    internal GpuPipelineCompilerReadResult Read(ulong pipeline, PipelineCreateFlags flags, VulkanPipelineIdentity identity,
        GpuPipelineCompilerReadRequest request, Action<string> checkOperation, CancellationToken cancellation,
        GpuPipelineConstructionIdentity? construction = null)
    {
        var witness = construction ?? Construction(identity, flags);
        string? absence = !_extension ? "VK_KHR_pipeline_executable_properties is unavailable."
            : !_feature ? "pipelineExecutableInfo is unavailable or was not enabled." : null;
        string? invalid = pipeline == 0 ? "The pipeline was disposed or has no native handle."
            : _failure ?? (!_requested ? "Compiler capture was not requested. This is unqueried evidence, not capability absence." : null);
        if (invalid is null && absence is null && (flags & PipelineCreateFlags.CreateCaptureStatisticsBitKhr) == 0)
            invalid = "The pipeline lacks VK_PIPELINE_CREATE_CAPTURE_STATISTICS_BIT_KHR.";
        if (invalid is null && absence is null && _api is null) invalid = "Pipeline executable entry points are unavailable.";
        return new VulkanCompilerRead(_api, _materializer, pipeline, witness, request, checkOperation, cancellation, _requireOwner)
            .Run(invalid, absence);
    }

    internal static GpuDiagnosticMetric Missing(string unit, string reason)
        => new(null, unit, "VK_KHR_pipeline_executable_properties", GpuDiagnosticStatus.Unsupported,
            reason, GpuDiagnosticProvenance.Unknown);
}

internal sealed class VulkanPipelineDiagnosticBinding
{
    readonly VulkanPipelineDiagnostics _diagnostics;
    readonly VulkanPipelineIdentity _identity;
    readonly PipelineCreateFlags _flags;
    internal GpuPipelineConstructionIdentity ConstructionIdentity { get; }
    internal VulkanPipelineDiagnosticBinding(VulkanPipelineDiagnostics diagnostics, VulkanPipelineIdentity identity, PipelineCreateFlags flags)
    {
        _diagnostics = diagnostics; _identity = identity; _flags = flags;
        ConstructionIdentity = diagnostics.Construction(identity, flags);
    }
    internal GpuPipelineCompilerReport Read(ulong handle)
        => _diagnostics.Read(handle, _flags, _identity, ConstructionIdentity);
    internal GpuPipelineCompilerReadResult Read(ulong handle, GpuPipelineCompilerReadRequest request, Action<string> check, CancellationToken cancellation)
        => _diagnostics.Read(handle, _flags, _identity, request, check, cancellation, ConstructionIdentity);
}
