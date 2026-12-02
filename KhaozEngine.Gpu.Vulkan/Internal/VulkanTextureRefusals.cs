namespace KhaozEngine.Gpu.Vulkan.Internal;

internal static class VulkanTextureRefusals
{
    internal static VulkanFeatureException Unsupported(GpuPixelFormat format, GpuTextureUsage usage)
        => new(VulkanFeatureRefusal.TextureFormatUsageUnsupported,
            $"The Vulkan device does not support the requested {format} texture with {usage} usage.")
        {
            FeatureName = nameof(IGpuResourceFactory.CreateTexture),
            Format = format,
            Usage = usage,
        };
}
