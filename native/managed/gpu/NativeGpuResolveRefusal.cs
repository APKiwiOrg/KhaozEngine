using KhaozEngine.Gpu;

namespace KhaozEngine.Native.Interop;

internal static class NativeGpuResolveRefusal
{
    internal static GpuTextureTransferArgumentException ShapeMismatch(string message,
        (IGpuTexture Texture, GpuTextureUsage Usage) source, (IGpuTexture Texture, GpuTextureUsage Usage) destination)
        => new(GpuTextureTransferRefusal.ResolveShapeMismatch, message, nameof(destination))
        {
            SourceWidth = source.Texture.Width,
            SourceHeight = source.Texture.Height,
            SourceFormat = source.Texture.Format,
            SourceSampleCount = source.Texture.SampleCount,
            SourceIsStaging = (source.Usage & GpuTextureUsage.Staging) != 0,
            DestinationWidth = destination.Texture.Width,
            DestinationHeight = destination.Texture.Height,
            DestinationFormat = destination.Texture.Format,
            DestinationSampleCount = destination.Texture.SampleCount,
            DestinationIsStaging = (destination.Usage & GpuTextureUsage.Staging) != 0,
        };
}
