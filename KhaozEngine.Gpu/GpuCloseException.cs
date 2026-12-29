using System.Collections.Immutable;

namespace KhaozEngine.Gpu;

/// <summary>Disposal left the GPU device or its hold on the borrowed window in place.</summary>
public sealed class GpuCloseException : GpuDiagnosticFailureException
{
    internal GpuCloseException(ImmutableArray<GpuDiagnosticFailure> failures, GpuCloseRefusal reason,
        bool mayHideWindow, GpuWindowKind? windowKind) : base(failures)
        => (Reason, MayHideWindow, WindowKind) = (reason, mayHideWindow, windowKind);

    /// <summary>What the host must do next.</summary>
    public GpuCloseRefusal Reason { get; }

    /// <summary>Whether the host can hide its window without losing a frame that close still waits for.</summary>
    public bool MayHideWindow { get; }

    /// <summary>The borrowed window's kind, or null for a headless device.</summary>
    public GpuWindowKind? WindowKind { get; }
}
