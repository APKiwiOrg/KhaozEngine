using System;
using System.Linq;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Gpu.Vulkan.Internal.Cpp.CppGpuCall;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Gpu.Vulkan.Internal.Cpp;

internal sealed unsafe partial class CppGpuFactory
{
    public IGpuTexture CreateTexture(in GpuTextureDescription d)
    {
        const GpuTextureUsage supported = GpuTextureUsage.Sampled | GpuTextureUsage.Cubemap |
            GpuTextureUsage.RenderTarget | GpuTextureUsage.DepthStencil | GpuTextureUsage.GenerateMipmaps | GpuTextureUsage.Storage;
        bool color = (d.Usage & GpuTextureUsage.RenderTarget) != 0;
        bool depth = (d.Usage & GpuTextureUsage.DepthStencil) != 0;
        bool cube = (d.Usage & GpuTextureUsage.Cubemap) != 0;
        bool generates = (d.Usage & GpuTextureUsage.GenerateMipmaps) != 0;
        if (!device.Capabilities.SupportsMsaaSampleCount((int)d.SampleCount))
        {
            if (generates && GpuSampleCountSet.Contains(GpuSampleCountSet.All, (int)d.SampleCount))
                throw Unsupported(nameof(CreateTexture));
            throw new ArgumentException("The texture sample count is unsupported by this Vulkan device.", nameof(d));
        }
        const GpuTextureUsage stagingWithMips = GpuTextureUsage.Staging | GpuTextureUsage.GenerateMipmaps;
        if ((d.Usage & stagingWithMips) == stagingWithMips)
            _ = VulkanViewPolicy.ForTexture(d.Usage);
        if ((d.Usage != GpuTextureUsage.Staging && (d.Usage & ~supported) != 0)
            || (color && depth) || (cube && (color || depth || d.ArrayLayers > 1))
            || (!depth && d.Format is GpuPixelFormat.D24UNormS8UInt or GpuPixelFormat.D32FloatS8UInt))
            throw Unsupported(nameof(CreateTexture));
        if (d.Width == 0 || d.Height == 0 || d.MipLevels == 0 || d.ArrayLayers == 0)
            throw new ArgumentOutOfRangeException(nameof(d), "A texture requires nonempty dimensions, levels and layers.");
        if ((color || depth) && (uint)d.Format > (uint)GpuPixelFormat.R32G32B32A32Float)
            throw new ArgumentOutOfRangeException("value", d.Format, "The attachment format is unknown.");
        var attachmentUsage = generates
            ? (d.Usage & ~GpuTextureUsage.GenerateMipmaps) | GpuTextureUsage.Sampled : d.Usage;
        if ((color || depth) && device.Capabilities.GetAttachmentUsages(d.Format)?.Contains(attachmentUsage) == false)
            throw Unsupported(nameof(CreateTexture));

        var desc = new khaoz_gpu_texture_desc
        {
            size = (uint)sizeof(khaoz_gpu_texture_desc),
            version = KHAOZ_GPU_DESCRIPTOR_VERSION,
            width = d.Width,
            height = d.Height,
            mip_levels = d.MipLevels,
            array_layers = d.ArrayLayers,
            format = (uint)d.Format,
            usage = (uint)d.Usage,
            sample_count = d.SampleCount,
            is_array = d.IsArray ? 1u : 0u,
        };
        ulong handle;
        khaoz_gpu_refusal refusal;
        Check(khaoz_gpu_texture_create(device.Handle, &desc, &handle, &refusal), in refusal,
            nameof(CreateTexture), nameof(d), "texture");
        return new CppGpuTexture(device, handle, d);
    }

    public IGpuSampler CreateSampler(in GpuSamplerDescription d) => CreateSampler(d, ownsSampler: true);

    internal CppGpuSampler CreateSampler(in GpuSamplerDescription d, bool ownsSampler)
    {
        var desc = new khaoz_gpu_sampler_desc
        {
            size = (uint)sizeof(khaoz_gpu_sampler_desc),
            version = KHAOZ_GPU_DESCRIPTOR_VERSION,
            address_u = (uint)d.AddressModeU,
            address_v = (uint)d.AddressModeV,
            address_w = (uint)d.AddressModeW,
            filter = (uint)d.Filter,
            max_anisotropy = d.MaximumAnisotropy,
            mip_lod_bias = d.MipLodBias,
        };
        ulong handle;
        khaoz_gpu_refusal refusal;
        Check(khaoz_gpu_sampler_create(device.Handle, &desc, &handle, &refusal), in refusal, nameof(CreateSampler), nameof(d));
        return new CppGpuSampler(device, handle, ownsSampler);
    }
}
