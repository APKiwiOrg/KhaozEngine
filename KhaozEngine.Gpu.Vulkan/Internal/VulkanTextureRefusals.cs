namespace KhaozEngine.Gpu.Vulkan.Internal;

internal static class VulkanTextureRefusals
{
    internal static GpuTextureTransferArgumentException MultisampledImage(string parameter, uint sourceSamples,
        uint destinationSamples) => new(GpuTextureTransferRefusal.MultisampledTransferImage,
            "A Vulkan buffer and image transfer requires a single-sample image.", parameter)
        {
            SourceSampleCount = sourceSamples,
            DestinationSampleCount = destinationSamples,
        };

    internal static VulkanFeatureException Unsupported(GpuPixelFormat format, GpuTextureUsage usage)
        => new(VulkanFeatureRefusal.TextureFormatUsageUnsupported,
            $"The Vulkan device does not support the requested {format} texture with {usage} usage.")
        {
            FeatureName = nameof(IGpuResourceFactory.CreateTexture),
            Format = format,
            Usage = usage,
        };
}
