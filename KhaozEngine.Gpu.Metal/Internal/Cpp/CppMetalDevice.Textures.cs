using System;
using System.Threading;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Gpu.Metal.Internal.Cpp.CppMetalCall;
using static KhaozEngine.Gpu.Metal.Internal.Cpp.CppMetalResource;
using static KhaozEngine.Gpu.Metal.MetalCandidateOperationRefusal;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_gpu_reason;

namespace KhaozEngine.Gpu.Metal.Internal.Cpp;

internal sealed unsafe partial class CppMetalDevice
{
    CppMetalSampler? _pointSampler;
    CppMetalSampler? _linearSampler;

    public IGpuSampler PointSampler => SharedSampler(ref _pointSampler, GpuSamplerDescription.Point);
    public IGpuSampler LinearSampler => SharedSampler(ref _linearSampler, GpuSamplerDescription.Linear);

    CppMetalSampler SharedSampler(ref CppMetalSampler? slot, in GpuSamplerDescription description)
    {
        RequireLive();
        if (Volatile.Read(ref slot) is { } value) return value;
        var candidate = ((CppMetalFactory)Factory).CreateSampler(description, shared: true);
        var prior = Interlocked.CompareExchange(ref slot, candidate, null);
        if (prior is null) return candidate;
        candidate.DisposeUnpublished();
        return prior;
    }

    public void UpdateTexture(IGpuTexture texture, byte[] data, uint x, uint y, uint width, uint height)
        => UpdateTexture(texture, data, x, y, width, height, 0, 0);

    public void UpdateTexture(IGpuTexture texture, byte[] data, uint x, uint y, uint width, uint height,
        uint mipLevel, uint arrayLayer)
    {
        const string command = nameof(UpdateTexture);
        ulong owner = RequireHandle();
        var target = Require<CppMetalTexture>(texture, nameof(texture), "texture", command);
        ulong image = target.RequireOwner(this, command, nameof(texture));
        ArgumentNullException.ThrowIfNull(data);
        var region = new khaoz_gpu_texture_region
        {
            size = (uint)sizeof(khaoz_gpu_texture_region),
            version = KHAOZ_GPU_DESCRIPTOR_VERSION,
            x = x,
            y = y,
            width = width,
            height = height,
            mip_level = mipLevel,
            array_layer = arrayLayer,
        };
        khaoz_gpu_refusal refusal;
        fixed (byte* bytes = data)
        {
            int status = khaoz_gpu_texture_update(owner, image, &region, bytes, (uint)data.Length, &refusal);
            if (NativeGpuApi.IsUnsupported(status, in refusal))
                throw Unsupported(TextureTransferNotImplemented, command);
            Check(status, in refusal, command, nameof(texture), "texture");
        }
    }

    public MappedData Map(IGpuTexture staging, GpuMapMode mode)
    {
        const string command = nameof(Map);
        ulong owner = RequireHandle();
        if (mode != GpuMapMode.Read)
            throw Unsupported(TextureTransferNotImplemented, command);
        var texture = Require<CppMetalTexture>(staging, nameof(staging), "texture", command);
        ulong image = texture.RequireOwner(this, command, nameof(staging));
        khaoz_gpu_refusal refusal;
        khaoz_gpu_texture_mapping result;
        int status = khaoz_gpu_texture_try_map(owner, image, 0, (uint)mode, &result, &refusal);
        CheckTextureMap(status, in refusal, command, nameof(staging));
        return new MappedData((nint)result.data, result.row_pitch, result.size_bytes);
    }

    public void Unmap(IGpuTexture staging)
    {
        const string command = nameof(Unmap);
        var texture = Require<CppMetalTexture>(staging, nameof(staging), "texture", command);
        ulong image = texture.RequireOwner(this, command, nameof(staging));
        khaoz_gpu_refusal refusal;
        int status = khaoz_gpu_texture_unmap(RequireHandle(), image, &refusal);
        CheckTextureMap(status, in refusal, command, nameof(staging));
    }

    void CheckTextureMap(int status, in khaoz_gpu_refusal refusal, string command, string parameter)
    {
        if ((khaoz_gpu_reason)refusal.reason == KHAOZ_GPU_REASON_STAGING)
            throw new GpuStagingMapArgumentException(GpuStagingMapRefusal.StagingUsageRequired,
                NativeGpuApi.Message(command), parameter)
            { Backend = Backend, ResourceKind = "texture", RequiredTextureUsage = GpuTextureUsage.Staging };
        Check(status, in refusal, command, parameter, "texture");
    }
}
