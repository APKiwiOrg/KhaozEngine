namespace KhaozEngine.Gpu.Metal.Internal;

internal static class MetalTextureCopyPolicy
{
    internal static GpuTextureTransferArgumentException ShapeMismatch(
        IGpuTexture source, uint sourceSlices, IGpuTexture destination, uint destinationSlices)
        => new(GpuTextureTransferRefusal.TextureShapeMismatch,
            "A Metal texture copy requires compatible shapes and pixel formats.", nameof(destination))
        {
            SourceWidth = source.Width,
            SourceHeight = source.Height,
            SourceFormat = source.Format,
            SourceMipLevels = source.MipLevels,
            SourceArrayLayers = sourceSlices,
            DestinationWidth = destination.Width,
            DestinationHeight = destination.Height,
            DestinationFormat = destination.Format,
            DestinationMipLevels = destination.MipLevels,
            DestinationArrayLayers = destinationSlices,
        };

    internal static void RequireSubresource(IGpuTexture texture, uint slices, uint mipLevel, uint arrayLayer,
        string side)
    {
        if (mipLevel >= texture.MipLevels)
            throw OutOfRange(nameof(mipLevel), mipLevel);
        if (arrayLayer >= slices)
            throw OutOfRange(nameof(arrayLayer), arrayLayer);

        GpuTextureTransferRangeException OutOfRange(string parameter, uint value)
            => new(GpuTextureTransferRefusal.SubresourceOutOfRange, parameter, value,
                "The selected Metal copy subresource is outside its texture.")
            {
                Side = side,
                MipLevel = mipLevel,
                ArrayLayer = arrayLayer,
                MipLevels = texture.MipLevels,
                ArrayLayers = slices,
            };
    }

    internal static void RequireNativeFormats(MetalTexture source, MetalTexture destination)
    {
        if (source.IsStaging && destination.IsStaging) return;
        if (MetalStagingLayout.BytesPerTexel(source.Format) != MetalStagingLayout.BytesPerTexel(destination.Format)
            || (!source.IsStaging && !destination.IsStaging
                && MetalFormats.ToPixelFormat(source.Format, source.Plan.DepthStencil)
                != MetalFormats.ToPixelFormat(destination.Format, destination.Plan.DepthStencil)))
            throw ShapeMismatch(source, source.SliceCount, destination, destination.SliceCount);
    }
}
