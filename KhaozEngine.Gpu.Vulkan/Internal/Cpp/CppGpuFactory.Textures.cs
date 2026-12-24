using KhaozEngine.Native.Interop;
using static KhaozEngine.Gpu.Vulkan.Internal.Cpp.CppGpuCall;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Gpu.Vulkan.Internal.Cpp;

internal sealed unsafe partial class CppGpuFactory
{
    public IGpuTexture CreateTexture(in GpuTextureDescription d)
    {
        var admission = VulkanTextureAdmission.For(d, device.Capabilities);
        if (admission.Plan.Staging)
            CppGpuStagingLayout.RequireCapacity(d, admission.StagingBytes);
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
        int status = khaoz_gpu_texture_create(device.Handle, &desc, &handle, &refusal);
        if (refusal.reason == (uint)khaoz_gpu_reason.KHAOZ_GPU_REASON_TEXTURE_FORMAT_USAGE)
            throw VulkanTextureRefusals.Unsupported((GpuPixelFormat)refusal.invalid_value, (GpuTextureUsage)refusal.required_usage);
        device.Check(status, in refusal, nameof(CreateTexture), nameof(d), "texture");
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
        device.Check(khaoz_gpu_sampler_create(device.Handle, &desc, &handle, &refusal), in refusal, nameof(CreateSampler), nameof(d));
        return new CppGpuSampler(device, handle, ownsSampler);
    }
}
