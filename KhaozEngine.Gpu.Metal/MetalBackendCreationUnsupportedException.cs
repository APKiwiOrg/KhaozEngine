using System;

namespace KhaozEngine.Gpu.Metal;

/// <summary>A structured MetalBackendCreation refusal.</summary>
public sealed class MetalBackendCreationUnsupportedException : NotSupportedException
{
    /// <summary>Creates a refusal with its required reason and existing diagnostic data.</summary>
    public MetalBackendCreationUnsupportedException(MetalBackendCreationRefusal reason, string message) : base(message)
    {
        Reason = reason;
    }

    /// <summary>Creates a refusal while retaining the native loader failure.</summary>
    public MetalBackendCreationUnsupportedException(MetalBackendCreationRefusal reason, string message, Exception inner)
        : base(message, inner) => Reason = reason;

    /// <summary>The rule that refused the operation.</summary>
    public MetalBackendCreationRefusal Reason { get; }

    /// <summary>MissingRequirement associated with the refused operation, when applicable.</summary>
    public string? MissingRequirement { get; init; }

    /// <summary>Backend associated with the refused operation, when applicable.</summary>
    public GpuBackendKind? Backend { get; init; }

    /// <summary>The requested window kind associated with the refused operation.</summary>
    public GpuWindowKind? WindowKind { get; init; }

    /// <summary>The refused creation operation.</summary>
    public string? Operation { get; init; }

    /// <summary>The process RID for a shared native runtime refusal.</summary>
    public string? RuntimeIdentifier { get; init; }

    /// <summary>The ABI required by the native bindings.</summary>
    public uint? ExpectedAbi { get; init; }

    /// <summary>The ABI reported by the loaded library, when available.</summary>
    public uint? ActualAbi { get; init; }
}
