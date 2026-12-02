using System;
using System.Linq;
using System.Numerics;

namespace KhaozEngine.Gpu.Vulkan.Internal;

internal readonly record struct VulkanTextureAdmission(VulkanTextureViewPlan Plan, ulong StagingBytes)
{
    internal static VulkanTextureAdmission For(in GpuTextureDescription d, in GpuCapabilities capabilities)
    {
        if (!capabilities.SupportsMsaaSampleCount((int)d.SampleCount))
            throw new ArgumentException("The texture sample count is unsupported by this Vulkan device.", nameof(d));

        RequireShape(d);
        var plan = VulkanViewPolicy.ForTexture(d.Usage);
        ulong stagingBytes = 0;
        if (plan.Staging)
        {
            stagingBytes = VulkanStagingLayout.TotalBytes(new(d.Width, d.Height, d.MipLevels, d.ArrayLayers, d.Format));
        }
        else
        {
            _ = VulkanFormats.ToVkFormat(d.Format, plan.DepthStencil);
            _ = VulkanFormats.ToSampleCount(d.SampleCount);
            RequireImageUsage(d, plan);
        }

        if (d.MipLevels > BitOperations.Log2(Math.Max(d.Width, d.Height)) + 1)
            throw new ArgumentException("The mip level count exceeds the texture's full mip chain.", nameof(d));

        if (plan.AttachmentView)
        {
            var usage = plan.DepthStencil ? GpuTextureUsage.DepthStencil : GpuTextureUsage.RenderTarget;
            if (plan.SampledView) usage |= GpuTextureUsage.Sampled;
            if (capabilities.GetAttachmentUsages(d.Format)?.Contains(usage) == false)
                throw VulkanTextureRefusals.Unsupported(d.Format, d.Usage);
        }
        return new(plan, stagingBytes);
    }

    static void RequireShape(in GpuTextureDescription description)
    {
        if (description.Width == 0 || description.Height == 0 || description.MipLevels == 0 || description.ArrayLayers == 0)
            throw new ArgumentOutOfRangeException(nameof(description), description.Width,
                "A Vulkan texture requires nonzero dimensions, levels and layers.");
    }

    static void RequireKnownUsage(GpuTextureUsage usage, GpuTextureUsage supported)
    {
        if ((usage & ~supported) != 0)
            throw new ArgumentOutOfRangeException(nameof(usage), usage, "The texture usage contains unknown flags.");
    }

    static void RequireImageUsage(in GpuTextureDescription d, VulkanTextureViewPlan plan)
    {
        const GpuTextureUsage supported = GpuTextureUsage.Sampled | GpuTextureUsage.Cubemap |
            GpuTextureUsage.RenderTarget | GpuTextureUsage.DepthStencil | GpuTextureUsage.GenerateMipmaps |
            GpuTextureUsage.Storage;
        RequireKnownUsage(d.Usage, supported);
        bool generate = (d.Usage & GpuTextureUsage.GenerateMipmaps) != 0;
        bool stencil = VulkanFormats.IsStencilFormat(d.Format);
        bool invalidFormat = plan.DepthStencil ? !stencil && d.Format != GpuPixelFormat.R32Float : stencil;
        bool invalidDepthUsage = plan.DepthStencil && ((d.Usage & GpuTextureUsage.RenderTarget) != 0 || generate);
        bool invalidCube = plan.Cubemap && (d.Width != d.Height || d.ArrayLayers > uint.MaxValue / 6);
        bool invalidSamples = d.SampleCount != 1 && (plan.Cubemap || plan.StorageView || generate || d.MipLevels != 1);
        if (invalidFormat || invalidDepthUsage || invalidCube || invalidSamples)
            throw VulkanTextureRefusals.Unsupported(d.Format, d.Usage);
    }
}
