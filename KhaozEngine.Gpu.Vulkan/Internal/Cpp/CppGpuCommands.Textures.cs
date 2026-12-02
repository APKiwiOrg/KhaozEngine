using KhaozEngine.Native.Interop;
using static KhaozEngine.Gpu.Vulkan.Internal.Cpp.CppGpuCall;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Gpu.Vulkan.Internal.Cpp;

internal sealed unsafe partial class CppGpuCommands
{
    public void CopyTexture(IGpuTexture src, IGpuTexture dst)
    {
        var source = Require<CppGpuTexture>(src, nameof(src), nameof(CopyTexture));
        var target = Require<CppGpuTexture>(dst, nameof(dst), nameof(CopyTexture));
        source.RequireSameShape(target);
        Copy(source, target, null, nameof(CopyTexture));
    }

    public void CopyTextureSubresource(IGpuTexture src, uint srcMipLevel, uint srcArrayLayer, IGpuTexture dst,
        uint width, uint height) => CopyTextureSubresource(src, srcMipLevel, srcArrayLayer, dst, 0, 0, width, height);

    public void CopyTextureSubresource(IGpuTexture src, uint srcMipLevel, uint srcArrayLayer,
        IGpuTexture dst, uint dstMipLevel, uint dstArrayLayer, uint width, uint height)
    {
        const string operation = nameof(CopyTextureSubresource);
        var source = Require<CppGpuTexture>(src, nameof(src), operation);
        var target = Require<CppGpuTexture>(dst, nameof(dst), operation);
        source.RequirePlane(srcMipLevel, srcArrayLayer, "source");
        target.RequirePlane(dstMipLevel, dstArrayLayer, "destination");

        var region = new khaoz_gpu_texture_copy_desc
        {
            size = (uint)sizeof(khaoz_gpu_texture_copy_desc),
            version = KHAOZ_GPU_DESCRIPTOR_VERSION,
            source_mip = srcMipLevel,
            source_layer = srcArrayLayer,
            target_mip = dstMipLevel,
            target_layer = dstArrayLayer,
            width = width,
            height = height,
        };
        Copy(source, target, &region, operation);
    }

    public void GenerateMipmaps(IGpuTexture texture)
    {
        const string operation = nameof(GenerateMipmaps);
        const string context = "a native Vulkan mip generation";
        if (texture is null)
            throw new GpuResourceOwnershipArgumentException(GpuResourceOwnershipRefusal.MissingResource,
                "Mip generation requires a native Vulkan texture.", nameof(texture))
            {
                ExpectedBackend = GpuBackendKind.VulkanNative,
                ExpectedType = typeof(CppGpuTexture),
                ResourceKind = "texture",
                Context = context,
            };

        var source = Require<CppGpuTexture>(texture, nameof(texture), context, "texture");
        khaoz_gpu_refusal refusal;
        int status = khaoz_gpu_commands_generate_mipmaps(Owner.Handle, Handle, source.Handle, &refusal);
        if (refusal.reason == (uint)khaoz_gpu_reason.KHAOZ_GPU_REASON_MIP_CHAIN_REQUIRED)
            throw new GpuTextureTransferArgumentException(GpuTextureTransferRefusal.MipChainRequired,
                Message(operation), nameof(texture))
            {
                MipLevels = refusal.invalid_value,
                IsStaging = refusal.required_usage != 0,
                NativeHandleMissing = refusal.binding != 0,
            };
        CheckRendering(status, in refusal, operation, "This command", "texture");
    }

    void Copy(CppGpuTexture source, CppGpuTexture target, khaoz_gpu_texture_copy_desc* region, string operation)
    {
        ulong targetHandle = target.Handle;
        khaoz_gpu_refusal refusal;
        int status = khaoz_gpu_commands_copy_texture(Owner.Handle, Handle, source.Handle, targetHandle, region, &refusal);
        string parameter = refusal.subject == targetHandle ? "dst" : "src";
        if (refusal.reason == (uint)khaoz_gpu_reason.KHAOZ_GPU_REASON_MULTISAMPLED_TRANSFER_IMAGE)
            throw VulkanTextureRefusals.MultisampledImage(parameter, source.SampleCount, target.SampleCount);
        Check(status, in refusal, operation, parameter, "texture");
    }
}
