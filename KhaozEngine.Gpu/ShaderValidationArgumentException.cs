using System;

namespace KhaozEngine.Gpu;

/// <summary>A shader validation refusal retaining the original ArgumentException contract.</summary>
public sealed class ShaderValidationArgumentException : ArgumentException
{
    /// <summary>Creates the refusal retaining the original parameter.</summary>
    public ShaderValidationArgumentException(ShaderValidationRefusal reason, string message, string? paramName)
        : base(message, paramName) => Reason = reason;

    /// <summary>The rule that refused this shader input.</summary>
    public ShaderValidationRefusal Reason { get; }

    /// <summary>The rejected shader payload or entry point length in bytes.</summary>
    public int? ByteLength { get; init; }

    /// <summary>The required byte width of a SPIR-V word.</summary>
    public int? WordBytes { get; init; }

    /// <summary>The supplied shader stage or binding visibility.</summary>
    public GpuShaderStages? Stage { get; init; }

    /// <summary>The stage required for this position in the program.</summary>
    public GpuShaderStages? ExpectedStage { get; init; }

    /// <summary>The rejected workgroup dimension, shader payload kind or precision flag.</summary>
    public uint? RejectedValue { get; init; }

    /// <summary>The payload kind required by the other stage in the program.</summary>
    public uint? ExpectedPayloadKind { get; init; }

    /// <summary>The zero-based compute workgroup axis.</summary>
    public uint? WorkgroupAxis { get; init; }

    /// <summary>The binding's logical descriptor set.</summary>
    public uint? Set { get; init; }

    /// <summary>The binding's slot within the logical descriptor set.</summary>
    public uint? Binding { get; init; }

    /// <summary>The binding's supplied resource kind.</summary>
    public GpuResourceKind? ResourceKind { get; init; }

    /// <summary>The supplied Metal argument namespace code.</summary>
    public uint? MetalNamespace { get; init; }

    /// <summary>The supplied index within the Metal argument namespace.</summary>
    public uint? MetalIndex { get; init; }
}
