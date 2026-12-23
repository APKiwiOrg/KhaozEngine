using System;

namespace KhaozEngine.Gpu.Metal;

/// <summary>A structured MetalBackendCreation refusal.</summary>
public sealed class MetalBackendCreationStateException : InvalidOperationException
{
    /// <summary>Creates a refusal with its required reason and existing diagnostic data.</summary>
    public MetalBackendCreationStateException(MetalBackendCreationRefusal reason, string message) : base(message)
    {
        Reason = reason;
    }

    /// <summary>The rule that refused the operation.</summary>
    public MetalBackendCreationRefusal Reason { get; }

    /// <summary>Detail associated with the refused operation, when applicable.</summary>
    public string? Detail { get; init; }

    /// <summary>NativeClass associated with the refused operation, when applicable.</summary>
    public string? NativeClass { get; init; }
    /// <summary>The device that could not create a command queue.</summary>
    public string? DeviceName { get; init; }

    /// <summary>The window kind associated with the refused operation.</summary>
    public GpuWindowKind? WindowKind { get; init; }

    /// <summary>The refused creation operation.</summary>
    public string? Operation { get; init; }

    /// <summary>The native operation that refused the request, when supplied.</summary>
    public string? NativeOperation { get; init; }

    /// <summary>The adapter key the frozen settings name, when they do not match the opened device.</summary>
    public string? AdapterKey { get; init; }
}
