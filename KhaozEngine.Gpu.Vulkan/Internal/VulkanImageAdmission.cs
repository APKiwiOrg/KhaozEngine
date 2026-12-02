using System;
using System.Collections.Generic;
using Silk.NET.Vulkan;

namespace KhaozEngine.Gpu.Vulkan.Internal;

internal sealed class VulkanImageAdmission
{
    const GpuTextureUsage Sampled = GpuTextureUsage.Sampled;
    const GpuTextureUsage Storage = GpuTextureUsage.Storage;
    const GpuTextureUsage Color = GpuTextureUsage.RenderTarget;
    const GpuTextureUsage Depth = GpuTextureUsage.DepthStencil;
    const GpuTextureUsage Supported = Sampled | Storage | Color | Depth |
        GpuTextureUsage.Cubemap | GpuTextureUsage.GenerateMipmaps;

    static readonly GpuTextureUsage[] Profiles =
        [GpuTextureUsage.None, Sampled, Storage, Sampled | Storage,
         Color, Color | Sampled, Color | Storage, Color | Sampled | Storage];

    const FormatFeatureFlags BlitFeatures = FormatFeatureFlags.BlitSrcBit | FormatFeatureFlags.BlitDstBit |
        FormatFeatureFlags.SampledImageFilterLinearBit;

    readonly Dictionary<(Format Format, ImageUsageFlags Usage, ImageCreateFlags Flags), ImageSupport> _images = new();
    readonly HashSet<Format> _linearBlits = [];

    readonly record struct ImageSupport(Result Status, ImageFormatProperties Limits);

    internal VulkanImageAdmission(Vk vk, PhysicalDevice device)
    {
        foreach (GpuPixelFormat pixel in Enum.GetValues<GpuPixelFormat>())
        {
            bool combined = VulkanFormats.IsStencilFormat(pixel);
            if (!combined)
                Probe(vk, device, VulkanFormats.ToVkFormat(pixel, depthStencil: false), false);
            if (combined || pixel == GpuPixelFormat.R32Float)
                Probe(vk, device, VulkanFormats.ToVkFormat(pixel, depthStencil: true), true);
        }
    }

    internal static ImageCreateFlags FlagsFor(bool cubemap) => ImageCreateFlags.CreateMutableFormatBit |
        (cubemap ? ImageCreateFlags.CreateCubeCompatibleBit : ImageCreateFlags.None);

    void Probe(Vk vk, PhysicalDevice device, Format format, bool depth)
    {
        vk.GetPhysicalDeviceFormatProperties(device, format, out FormatProperties features);
        if ((features.OptimalTilingFeatures & BlitFeatures) == BlitFeatures)
            _linearBlits.Add(format);

        foreach (GpuTextureUsage optional in Profiles)
        {
            if (depth && (optional & Color) != 0)
                continue;
            var declared = optional | (depth ? GpuTextureUsage.DepthStencil : GpuTextureUsage.None);
            var usage = VulkanFormats.ToImageUsage(VulkanViewPolicy.ForTexture(declared).Usage);
            ProbeProfile(vk, device, format, usage, FlagsFor(false));
            ProbeProfile(vk, device, format, usage, FlagsFor(true));
        }
    }

    void ProbeProfile(Vk vk, PhysicalDevice device, Format format, ImageUsageFlags usage, ImageCreateFlags flags)
    {
        var status = vk.GetPhysicalDeviceImageFormatProperties(device, format, ImageType.Type2D,
            ImageTiling.Optimal, usage, flags, out ImageFormatProperties limits);
        _images.Add((format, usage, flags), new(status, limits));
    }

    internal void Require(in VulkanImageSpec spec, in ImageCreateInfo image)
    {
        bool multisampled = spec.SampleCount != 1;
        bool invalidShape = (spec.Cubemap && spec.Width != spec.Height) ||
            (multisampled && (spec.Cubemap || spec.MipLevels != 1 || (spec.DeclaredUsage & Storage) != 0));
        if (invalidShape || (spec.DeclaredUsage & ~Supported) != 0 ||
            !_images.TryGetValue((image.Format, image.Usage, image.Flags), out var entry) ||
            entry.Status == Result.ErrorFormatNotSupported)
            throw VulkanTextureRefusals.Unsupported(spec.Format, spec.DeclaredUsage);
        VulkanResultCodes.Require(entry.Status, "vkGetPhysicalDeviceImageFormatProperties");

        var limits = entry.Limits;
        if (image.Extent.Width > limits.MaxExtent.Width || image.Extent.Height > limits.MaxExtent.Height ||
            image.MipLevels > limits.MaxMipLevels || image.ArrayLayers > limits.MaxArrayLayers ||
            (limits.SampleCounts & image.Samples) == 0 ||
            ((spec.DeclaredUsage & GpuTextureUsage.GenerateMipmaps) != 0 &&
             (spec.DepthStencil || spec.SampleCount != 1 || !_linearBlits.Contains(image.Format))))
            throw VulkanTextureRefusals.Unsupported(spec.Format, spec.DeclaredUsage);
    }
}
