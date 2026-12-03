using System;

namespace KhaozEngine.Gpu.Vulkan;

/// <summary>A structured VulkanFeature refusal.</summary>
public sealed class VulkanFeatureException : NotSupportedException
{
    /// <summary>Creates a refusal with its required reason and existing diagnostic data.</summary>
    public VulkanFeatureException(VulkanFeatureRefusal reason, string message) : base(message)
    {
        Reason = reason;
    }

    /// <summary>The rule that refused the operation.</summary>
    public VulkanFeatureRefusal Reason { get; }

    /// <summary>FeatureName associated with the refused operation, when applicable.</summary>
    public string? FeatureName { get; init; }

    /// <summary>DeviceName associated with the refused operation, when applicable.</summary>
    public string? DeviceName { get; init; }

    /// <summary>The texture or attachment format associated with the refused operation.</summary>
    public GpuPixelFormat? Format { get; init; }

    /// <summary>The usage of the refused texture.</summary>
    public GpuTextureUsage? Usage { get; init; }

    /// <summary>The zero-based color attachment associated with the refused operation.</summary>
    public int? AttachmentIndex { get; init; }

    /// <summary>The reason the requested pipeline diagnostic is unavailable.</summary>
    public GpuDiagnosticAvailabilityReason? DiagnosticReason { get; init; }

    /// <summary>The pipeline whose diagnostic read was refused.</summary>
    public ulong? PipelineHandle { get; init; }

    /// <summary>The frozen diagnostic capture request that was refused.</summary>
    public GpuPipelineDiagnosticRequest? DiagnosticRequest { get; init; }
}
