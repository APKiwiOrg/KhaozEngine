namespace KhaozEngine.Gpu.Vulkan.Internal.Cpp;

internal static class CppGpuStagingLayout
{
    internal static void RequireCapacity(in GpuTextureDescription d, ulong packedBytes)
    {
        // Each native mip has up to three trailing bytes to align its Vulkan buffer-copy offset.
        if (packedBytes + 3UL * d.MipLevels * d.ArrayLayers <= uint.MaxValue) return;

        ulong layerPitch = 0;
        for (uint level = 0; level < d.MipLevels; level++)
        {
            uint width = VulkanStagingLayout.MipDimension(d.Width, level);
            uint height = VulkanStagingLayout.MipDimension(d.Height, level);
            ulong bytes = VulkanStagingLayout.RegionSize(width, height, 1, d.Format);
            layerPitch += (bytes + 3) & ~3UL;
        }

        VulkanStagingLayout.Fits(layerPitch * d.ArrayLayers,
            new(d.Width, d.Height, d.MipLevels, d.ArrayLayers, d.Format), "padded staging size");
    }
}
