using System;
using KhaozEngine.Gpu.Internal;
using Silk.NET.Vulkan;

namespace KhaozEngine.Gpu.Vulkan.Internal;

internal interface IVulkanPipelineExecutableApi
{
    Result Properties(ulong pipeline, ref uint count, Span<PipelineExecutablePropertiesKHR> values);
    Result Statistics(ulong pipeline, uint executable, ref uint count, Span<PipelineExecutableStatisticKHR> values);
}

/// <summary>Cold collection. Native materialization is admitted by a frozen per-read request.</summary>
internal sealed partial class VulkanPipelineDiagnostics
{
    internal const string EnvVarName = "KE_VULKAN_PIPELINE_DIAGNOSTICS";
    internal static VulkanPipelineDiagnostics Production { get; } = new(false, false, false, null, "validation=unknown,statistics=off");
    internal static readonly GpuPipelineCompilerReadRequest MaximumRequest = new(64, 256, 16384, 256, 16384, 4);
    readonly bool _requested, _extension, _feature;
    IVulkanPipelineExecutableApi? _api;
    readonly string _configuration;
    readonly string? _failure;
    readonly IVulkanCompilerMaterializer _materializer;
    readonly GpuEffectiveDiagnosticConfiguration? _effective;
    internal VulkanPipelineDiagnostics WithConfiguration(GpuEffectiveDiagnosticConfiguration? effective)
        => new(_requested, _extension, _feature, _api, _configuration, _failure, _materializer, effective);

    internal VulkanPipelineDiagnostics(bool requested, bool extensionSupported, bool featureEnabled,
        IVulkanPipelineExecutableApi? api, string configuration, string? failure = null,
        IVulkanCompilerMaterializer? materializer = null, GpuEffectiveDiagnosticConfiguration? effective = null)
    {
        _requested = requested; _extension = extensionSupported; _feature = featureEnabled;
        _api = api; _configuration = configuration; _failure = failure;
        _materializer = materializer ?? VulkanCompilerMaterializer.Instance; _effective = effective;
    }

    internal GpuPipelineConstructionIdentity Construction(VulkanPipelineIdentity identity, PipelineCreateFlags flags)
        => CreateConstructionIdentity(identity, _effective is not null ? GpuDiagnosticIdentityEncoding.Configuration(_effective)
            : GpuDiagnosticIdentityEncoding.Text($"VK_KHR_pipeline_executable_properties,requested={_requested},extension={_extension},"
                + $"pipelineExecutableInfo={_feature},flags={(uint)flags},{_configuration},{identity.CompilerFlags}", "vulkan.diagnostic-configuration/1"));

    internal static GpuPipelineConstructionIdentity CreateConstructionIdentity(VulkanPipelineIdentity identity,
        GpuDiagnosticDigest configuration)
        => new(GpuDiagnosticIdentityEncoding.Known(identity.PipelineSha256, "vulkan.pipeline/1"),
            GpuDiagnosticIdentityEncoding.Stages("source", identity.Stages),
            GpuDiagnosticIdentityEncoding.Stages("artifact", identity.Stages),
            GpuDiagnosticIdentityEncoding.Known(identity.LayoutSha256, "vulkan.layout/1"),
            configuration, identity.CodeGeneration, identity.CompilerFlags, identity.LocalSizeX, identity.LocalSizeY,
            identity.LocalSizeZ, identity.Stages);

    internal static GpuPipelineConstructionIdentity DisabledIdentity { get; } = Production.Construction(new("", "", "", "", "unavailable"), 0);
    internal static GpuPipelineCompilerReport Disabled(bool disposed)
        => new(DisabledIdentity, disposed ? GpuDiagnosticStatus.Invalid : GpuDiagnosticStatus.Unsupported,
            disposed ? "The pipeline was disposed." : "Pipeline diagnostics were not requested on this device.", []);
}
