using System;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Gpu.Metal.Internal.Cpp.CppMetalCall;
using static KhaozEngine.Gpu.Metal.MetalCandidateOperationRefusal;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_gpu_reason;

namespace KhaozEngine.Gpu.Metal.Internal.Cpp;

internal sealed unsafe partial class CppMetalFactory
{
    public IGpuTexture CreateTexture(in GpuTextureDescription d)
    {
        const string command = nameof(CreateTexture);
        ulong owner = device.RequireHandle();
        _ = MetalViewPolicy.ForTexture(d.Usage, d.ArrayLayers, d.SampleCount, d.IsArray);
        if ((d.Usage & GpuTextureUsage.Storage) != 0)
            throw device.Unsupported(ComputeNotImplemented, command);
        if (d.Usage == GpuTextureUsage.Staging)
            _ = MetalStagingLayout.TotalBytes(new(d.Width, d.Height, d.MipLevels, d.ArrayLayers, d.Format));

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
        khaoz_gpu_refusal refusal;
        ulong result;
        int status = khaoz_gpu_texture_create(owner, &desc, &result, &refusal);
        Check(status, in refusal, command, nameof(d), "texture");
        return new CppMetalTexture(device, result, in d);
    }

    public IGpuSampler CreateSampler(in GpuSamplerDescription d) => CreateSampler(d, shared: false);

    internal CppMetalSampler CreateSampler(in GpuSamplerDescription d, bool shared)
    {
        const string command = nameof(CreateSampler);
        ulong owner = device.RequireHandle();
        var desc = new khaoz_gpu_sampler_desc
        {
            size = (uint)sizeof(khaoz_gpu_sampler_desc),
            version = KHAOZ_GPU_DESCRIPTOR_VERSION,
            filter = (uint)d.Filter,
            address_u = (uint)d.AddressModeU,
            address_v = (uint)d.AddressModeV,
            address_w = (uint)d.AddressModeW,
            max_anisotropy = d.MaximumAnisotropy,
            mip_lod_bias = d.MipLodBias,
        };
        khaoz_gpu_refusal refusal;
        ulong handle;
        int status = khaoz_gpu_sampler_create(owner, &desc, &handle, &refusal);
        if ((khaoz_gpu_reason)refusal.reason == KHAOZ_GPU_REASON_SAMPLER_ADDRESS)
        {
            string message = NativeGpuApi.Message(command);
            if (status == (int)khaoz_status_code.KHAOZ_ERROR_UNSUPPORTED)
                throw new MetalResourceUnsupportedException(MetalResourceUnsupportedRefusal.SamplerBorderColor, message)
                { Sampler = d };
            throw new ArgumentOutOfRangeException(nameof(d), (GpuSamplerAddress)refusal.invalid_value, message);
        }
        if ((khaoz_gpu_reason)refusal.reason == KHAOZ_GPU_REASON_SAMPLER_FILTER)
            throw new ArgumentOutOfRangeException(nameof(d), d.Filter, NativeGpuApi.Message(command));
        Check(status, in refusal, command, nameof(d), "sampler");
        return new CppMetalSampler(device, handle, shared);
    }
}

internal sealed class CppMetalTexture(CppMetalDevice owner, ulong handle, in GpuTextureDescription description)
    : CppMetalResource(owner, handle, "texture"), IGpuTexture
{
    internal GpuTextureDescription Description { get; } = description;
    public uint Width => Description.Width;
    public uint Height => Description.Height;
    public uint MipLevels => Description.MipLevels;
    public uint ArrayLayers => Description.ArrayLayers;
    public uint SampleCount => Description.SampleCount;
    public GpuPixelFormat Format => Description.Format;
    public GpuTextureUsage Usage => Description.Usage;
    internal bool IsStaging => Usage == GpuTextureUsage.Staging;
    internal uint Slices => (Usage & GpuTextureUsage.Cubemap) != 0 ? ArrayLayers * 6 : ArrayLayers;
    internal MetalStagingShape Shape => new(Width, Height, MipLevels, Slices, Format);
}

internal sealed class CppMetalSampler(CppMetalDevice owner, ulong handle, bool shared)
    : CppMetalResource(owner, handle, "sampler"), IGpuSampler
{
    public override void Dispose()
    {
        if (!shared) base.Dispose();
    }

    internal void DisposeUnpublished() => base.Dispose();
}
