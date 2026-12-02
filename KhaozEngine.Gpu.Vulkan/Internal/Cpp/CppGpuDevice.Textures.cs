using System;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Gpu.Vulkan.Internal.Cpp.CppGpuCall;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_gpu_reason;

namespace KhaozEngine.Gpu.Vulkan.Internal.Cpp;

internal sealed unsafe partial class CppGpuDevice
{
    public void UpdateTexture(IGpuTexture texture, byte[] data, uint x, uint y, uint width, uint height)
        => UpdateTexture(texture, data, x, y, width, height, 0, 0);

    public void UpdateTexture(IGpuTexture texture, byte[] data, uint x, uint y, uint width, uint height,
        uint mipLevel, uint arrayLayer)
    {
        ArgumentNullException.ThrowIfNull(data);
        var target = CppGpuResource.Require<CppGpuTexture>(texture, nameof(texture), nameof(UpdateTexture));
        VulkanUploadBounds.RequireArrayLayer(arrayLayer, target.Layers);
        VulkanUploadBounds.RequireMipLevel(mipLevel, target.MipLevels);
        VulkanUploadBounds.RequireRegionFits(mipLevel, x, y, width, height, target.Width, target.Height);
        // The payload refusal precedes the native handle checks, as it does on the control.
        if ((ulong)data.Length < VulkanStagingLayout.RequiredUploadBytes(width, height, target.Format))
            throw new ArgumentException("The texture upload payload is shorter than its region.", nameof(data));
        var region = new khaoz_gpu_texture_region
        {
            size = (uint)sizeof(khaoz_gpu_texture_region),
            version = KHAOZ_GPU_DESCRIPTOR_VERSION,
            mip_level = mipLevel,
            array_layer = arrayLayer,
            x = x,
            y = y,
            width = width,
            height = height,
        };
        khaoz_gpu_refusal refusal;
        fixed (byte* source = data)
        {
            int status = khaoz_gpu_texture_update(Handle, target.Handle, &region, source, (uint)data.Length, &refusal);
            if (refusal.reason == (uint)KHAOZ_GPU_REASON_MULTISAMPLED_TRANSFER_IMAGE)
                throw VulkanTextureRefusals.MultisampledImage(nameof(texture), 1, target.SampleCount);
            Check(status, in refusal, nameof(UpdateTexture),
                refusal.reason == (uint)KHAOZ_GPU_REASON_UPLOAD_DATA ? nameof(data) : nameof(texture), "texture");
        }
    }

    public MappedData Map(IGpuTexture staging, GpuMapMode mode)
        => MapTexture(CppGpuTexture.RequireMappable(staging, nameof(Map)), mode, 0, nameof(Map));

    public MappedData MapForRead(IGpuTexture staging, IGpuFence fence)
    {
        ArgumentNullException.ThrowIfNull(fence);
        var target = CppGpuTexture.RequireMappable(staging, nameof(MapForRead));
        var completion = CppGpuResource.Require<CppGpuFence>(fence, nameof(fence), nameof(MapForRead));
        return MapTexture(target, GpuMapMode.Read, completion.Handle, nameof(MapForRead));
    }

    MappedData MapTexture(CppGpuTexture target, GpuMapMode mode, ulong fence, string operation)
    {
        khaoz_gpu_texture_mapping mapped;
        khaoz_gpu_refusal refusal;
        int status = khaoz_gpu_texture_try_map(Handle, target.Handle, fence, (uint)mode, &mapped, &refusal);
        Check(status, in refusal, operation, fence != 0 && refusal.subject == fence ? "fence" : "staging", "texture");
        if (fence != 0 && mapped.data == null)
            throw new GpuStagingMapStateException(GpuStagingMapRefusal.CompletionNotSignaled,
                "The staging texture or its fence has unfinished GPU work.")
            { Backend = Backend, Command = operation };
        return new((nint)mapped.data, mapped.row_pitch, mapped.size_bytes);
    }

    public void Unmap(IGpuTexture staging)
    {
        var target = CppGpuTexture.RequireMappable(staging, nameof(Unmap));
        khaoz_gpu_refusal refusal;
        Check(khaoz_gpu_texture_unmap(Handle, target.Handle, &refusal), in refusal, nameof(Unmap), nameof(staging), "texture");
    }
}
