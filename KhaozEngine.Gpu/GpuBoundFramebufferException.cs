using System;

namespace KhaozEngine.Gpu;

/// <summary>A structured refusal of a command requiring a bound framebuffer or its depth attachment.</summary>
public sealed class GpuBoundFramebufferException : InvalidOperationException
{
    /// <summary>Creates a refusal with its required reason and original diagnostic message.</summary>
    public GpuBoundFramebufferException(GpuBoundFramebufferRefusal reason, string message) : base(message)
        => Reason = reason;

    /// <summary>The framebuffer rule that refused the command.</summary>
    public GpuBoundFramebufferRefusal Reason { get; }

    /// <summary>The name of the refused <see cref="IGpuCommandList"/> member.</summary>
    public string? Command { get; init; }

    /// <summary>The pipeline colour output count when colour counts differ.</summary>
    public int? PipelineColourCount { get; init; }

    /// <summary>The framebuffer colour attachment count when colour counts differ.</summary>
    public int? FramebufferColourCount { get; init; }

    /// <summary>The zero-based colour attachment whose format differs, or null for depth.</summary>
    public uint? ColourAttachmentIndex { get; init; }

    /// <summary>The pipeline format at the incompatible attachment, or null when absent.</summary>
    public GpuPixelFormat? PipelineFormat { get; init; }

    /// <summary>The framebuffer format at the incompatible attachment, or null when absent.</summary>
    public GpuPixelFormat? FramebufferFormat { get; init; }

    /// <summary>The set slot that samples the framebuffer attachment.</summary>
    public uint? Slot { get; init; }

    /// <summary>The binding within the set that samples the framebuffer attachment.</summary>
    public uint? Binding { get; init; }
}
