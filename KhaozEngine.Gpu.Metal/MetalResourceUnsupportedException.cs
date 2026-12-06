using System;

namespace KhaozEngine.Gpu.Metal;

/// <summary>Identifies a combination the Metal device cannot create.</summary>
public enum MetalResourceUnsupportedRefusal
{
    TextureFormatUsage,
    SamplerBorderColor,
}

/// <summary>A Metal resource request that exceeds the selected device's supported combinations.</summary>
public sealed class MetalResourceUnsupportedException(MetalResourceUnsupportedRefusal reason, string message)
    : NotSupportedException(message)
{
    public MetalResourceUnsupportedRefusal Reason { get; } = reason;
    public GpuBackendKind Backend => GpuBackendKind.MetalNative;
    public GpuPixelFormat? Format { get; init; }
    public GpuTextureUsage? Usage { get; init; }
    public GpuSamplerDescription? Sampler { get; init; }
}
