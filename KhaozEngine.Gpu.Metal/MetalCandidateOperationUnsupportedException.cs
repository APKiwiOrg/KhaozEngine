using System;

namespace KhaozEngine.Gpu.Metal;

/// <summary>Identifies the unavailable Metal candidate operation family.</summary>
public enum MetalCandidateOperationRefusal
{
    RecordingNotImplemented,
    BufferTransferNotImplemented,
    TextureTransferNotImplemented,
    GraphicsResourcesNotImplemented,
    GraphicsShaderNotImplemented,
    ComputeNotImplemented,
    DiagnosticsNotImplemented,
    PresentationNotImplemented,
}

/// <summary>A request for an operation the Metal candidate cannot perform.</summary>
public sealed class MetalCandidateOperationUnsupportedException(
    MetalCandidateOperationRefusal reason, string command) : NotSupportedException(
    $"The Metal candidate does not support {command}.")
{
    public MetalCandidateOperationRefusal Reason { get; } = reason;
    public string Command { get; } = command;
    public GpuBackendKind Backend => GpuBackendKind.MetalNative;
}
