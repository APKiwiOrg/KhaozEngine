using System.Globalization;

namespace KhaozEngine.Gpu.Vulkan.Internal;

/// <summary>Texture transfer refusals shared by both Vulkan providers, raised before anything is recorded.</summary>
internal static class VulkanTransferAdmission
{
    /// <summary>One side of a subresource copy.</summary>
    internal readonly record struct Side(bool Staging, uint MipLevels, uint ArrayLayers, uint SampleCount,
        uint MipLevel, uint ArrayLayer);

    internal static void RequireSubresourceCopy(in Side source, in Side destination)
    {
        RequireSubresources(source, destination);
        RequireSingleSampleImage(source.Staging, source.SampleCount, destination.Staging, destination.SampleCount);
    }

    internal static void RequireSubresources(in Side source, in Side destination)
    {
        // Staging sides first: the software layout always refused them, and an image side used to reach the driver.
        if (source.Staging) RequireSubresource(source, "source");
        if (destination.Staging) RequireSubresource(destination, "destination");
        if (!source.Staging) RequireSubresource(source, "source");
        if (!destination.Staging) RequireSubresource(destination, "destination");
    }

    internal static void RequireSingleSampleImage(bool sourceStaging, uint sourceSamples, bool destinationStaging,
        uint destinationSamples)
    {
        if (sourceStaging != destinationStaging && (sourceStaging ? destinationSamples : sourceSamples) != 1)
            throw VulkanTextureRefusals.MultisampledImage(sourceStaging ? "dst" : "src", sourceSamples, destinationSamples);
    }

    internal static void RequireSubresource(uint mipLevels, uint arrayLayers, uint mipLevel, uint arrayLayer,
        string? side = null)
    {
        if (mipLevel < mipLevels && arrayLayer < arrayLayers) return;

        bool mip = mipLevel >= mipLevels;
        uint named = mip ? mipLevel : arrayLayer;
        throw new GpuTextureTransferRangeException(GpuTextureTransferRefusal.SubresourceOutOfRange,
            mip ? nameof(mipLevel) : nameof(arrayLayer), named,
            (mip ? "Mip level " : "Array layer ") + named.ToString(CultureInfo.InvariantCulture)
            + " is outside a native Vulkan texture with "
            + (mip ? mipLevels : arrayLayers).ToString(CultureInfo.InvariantCulture)
            + (mip ? " mip levels." : " array layers.")
            + " A copy that names it reads or writes whatever follows the texture's storage.")
        {
            Side = side,
            MipLevel = mipLevel,
            ArrayLayer = arrayLayer,
            MipLevels = mipLevels,
            ArrayLayers = arrayLayers,
        };
    }

    static void RequireSubresource(in Side side, string name)
        => RequireSubresource(side.MipLevels, side.ArrayLayers, side.MipLevel, side.ArrayLayer, name);
}
