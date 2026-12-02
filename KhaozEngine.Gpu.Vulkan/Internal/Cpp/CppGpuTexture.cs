namespace KhaozEngine.Gpu.Vulkan.Internal.Cpp;

internal sealed class CppGpuTexture(CppGpuDevice owner, ulong handle, GpuTextureDescription description)
    : CppGpuResource(owner, handle, "texture"), IGpuTexture
{
    public uint Width => description.Width;
    public uint Height => description.Height;
    public uint MipLevels => description.MipLevels;
    public uint SampleCount => description.SampleCount;
    public GpuPixelFormat Format => description.Format;
    internal GpuTextureUsage Usage => description.Usage;

    internal uint Layers => (description.Usage & GpuTextureUsage.Cubemap) != 0 ? checked(6u * description.ArrayLayers) : description.ArrayLayers;

    internal void RequirePlane(uint mip, uint layer, string side)
    {
        if (mip < MipLevels && layer < Layers) return;
        throw new GpuTextureTransferRangeException(GpuTextureTransferRefusal.SubresourceOutOfRange,
            mip >= MipLevels ? nameof(mip) : nameof(layer), mip >= MipLevels ? mip : layer,
            "The copy names a texture subresource that does not exist.")
        { Side = side, MipLevel = mip, MipLevels = MipLevels, ArrayLayer = layer, ArrayLayers = Layers };
    }

    internal void RequireSameShape(CppGpuTexture destination)
    {
        if (Width == destination.Width && Height == destination.Height && MipLevels == destination.MipLevels
            && Layers == destination.Layers && Format == destination.Format) return;

        throw new GpuTextureTransferArgumentException(GpuTextureTransferRefusal.TextureShapeMismatch,
            "A whole-texture copy requires matching width, height, mip count, layer count and format.",
            nameof(destination))
        {
            SourceWidth = Width,
            SourceHeight = Height,
            SourceFormat = Format,
            SourceMipLevels = MipLevels,
            SourceArrayLayers = Layers,
            DestinationWidth = destination.Width,
            DestinationHeight = destination.Height,
            DestinationFormat = destination.Format,
            DestinationMipLevels = destination.MipLevels,
            DestinationArrayLayers = destination.Layers,
        };
    }
}

internal sealed class CppGpuSampler(CppGpuDevice owner, ulong handle, bool ownsSampler)
    : CppGpuResource(owner, handle, "sampler", ownsSampler), IGpuSampler;
