using KhaozEngine.Native.Interop;
using static KhaozEngine.Gpu.Metal.Internal.Cpp.CppMetalCall;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_gpu_reason;

namespace KhaozEngine.Gpu.Metal.Internal.Cpp;

internal sealed unsafe partial class CppMetalCommands
{
    public void CopyTexture(IGpuTexture src, IGpuTexture dst) => CopyTextureCore(src, dst, null, nameof(CopyTexture));

    public void CopyTextureSubresource(IGpuTexture src, uint srcMipLevel, uint srcArrayLayer, IGpuTexture dst,
        uint width, uint height) => CopyTextureSubresource(src, srcMipLevel, srcArrayLayer, dst, 0, 0, width, height);

    public void CopyTextureSubresource(IGpuTexture src, uint srcMipLevel, uint srcArrayLayer, IGpuTexture dst,
        uint dstMipLevel, uint dstArrayLayer, uint width, uint height)
    {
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
        CopyTextureCore(src, dst, &region, nameof(CopyTextureSubresource));
    }

    void CopyTextureCore(IGpuTexture src, IGpuTexture dst, khaoz_gpu_texture_copy_desc* region, string command)
    {
        ulong device = Owner.RequireHandle();
        var sourceTexture = Require<CppMetalTexture>(src, nameof(src), "texture", command);
        ulong source = sourceTexture.RequireOwner(Owner, command, nameof(src));
        var destinationTexture = Require<CppMetalTexture>(dst, nameof(dst), "texture", command);
        ulong destination = destinationTexture.RequireOwner(Owner, command, nameof(dst));
        ulong list = RequireRecording(command, device);
        if (region != null)
        {
            RequireSubresource(sourceTexture, region->source_mip, region->source_layer, "source");
            RequireSubresource(destinationTexture, region->target_mip, region->target_layer, "destination");
        }

        khaoz_gpu_refusal refusal;
        int status = khaoz_gpu_commands_copy_texture(device, list, source, destination, region, &refusal);
        switch ((khaoz_gpu_reason)refusal.reason)
        {
            case KHAOZ_GPU_REASON_RANGE when region == null && refusal.subject == destination
                && refusal.expected_owner == source:
                throw new GpuTextureTransferArgumentException(GpuTextureTransferRefusal.TextureShapeMismatch,
                    NativeGpuApi.Message(command), nameof(destination))
                {
                    SourceWidth = src.Width,
                    SourceHeight = src.Height,
                    SourceFormat = src.Format,
                    SourceMipLevels = src.MipLevels,
                    SourceArrayLayers = sourceTexture.ArrayLayers,
                    DestinationWidth = dst.Width,
                    DestinationHeight = dst.Height,
                    DestinationFormat = dst.Format,
                    DestinationMipLevels = dst.MipLevels,
                    DestinationArrayLayers = destinationTexture.ArrayLayers,
                };
            case KHAOZ_GPU_REASON_ALIGNMENT:
                bool target = refusal.subject == destination;
                MetalCopyAlignment.RequireAlignedOffset(refusal.binding, target ? "destination" : "source",
                    "A native Metal staging-to-staging texture copy",
                    target ? "destination subresource" : "source subresource");
                break;
            case KHAOZ_GPU_REASON_MULTISAMPLED_TRANSFER_IMAGE:
                throw new GpuTextureTransferArgumentException(GpuTextureTransferRefusal.MultisampledTransferImage,
                    NativeGpuApi.Message(command), nameof(destination))
                {
                    SourceSampleCount = src.SampleCount,
                    DestinationSampleCount = dst.SampleCount,
                    SourceIsStaging = sourceTexture.IsStaging,
                    DestinationIsStaging = destinationTexture.IsStaging,
                };
        }
        Check(status, in refusal, command, refusal.subject == destination ? nameof(dst) : nameof(src), "texture");
    }

    static void RequireSubresource(CppMetalTexture texture, uint mipLevel, uint arrayLayer, string side)
    {
        if (mipLevel >= texture.MipLevels)
            throw SubresourceOutOfRange(nameof(mipLevel), mipLevel);
        if (arrayLayer >= texture.Slices)
            throw SubresourceOutOfRange(nameof(arrayLayer), arrayLayer);

        GpuTextureTransferRangeException SubresourceOutOfRange(string parameter, uint value)
            => new(GpuTextureTransferRefusal.SubresourceOutOfRange, parameter, value,
                "The selected Metal copy subresource is outside its texture.")
            {
                Side = side,
                MipLevel = mipLevel,
                ArrayLayer = arrayLayer,
                MipLevels = texture.MipLevels,
                ArrayLayers = texture.Slices,
            };
    }

    public void ResolveTexture(IGpuTexture src, IGpuTexture dst) => ResolveTexture(src, dst, preserveSource: false);

    public void ResolveTexture(IGpuTexture src, IGpuTexture dst, bool preserveSource)
    {
        const string command = nameof(ResolveTexture);
        ulong device = Owner.RequireHandle();
        var source = Require<CppMetalTexture>(src, nameof(src), "texture", command);
        var destination = Require<CppMetalTexture>(dst, nameof(dst), "texture", command);
        var request = new khaoz_gpu_texture_resolve_desc
        {
            size = (uint)sizeof(khaoz_gpu_texture_resolve_desc),
            version = KHAOZ_GPU_DESCRIPTOR_VERSION,
            source = source.RequireOwner(Owner, command, nameof(src)),
            destination = destination.RequireOwner(Owner, command, nameof(dst)),
            preserve_source = preserveSource ? 1u : 0u,
        };
        ulong list = RequireRecording(command, device);
        khaoz_gpu_refusal refusal;
        int status = khaoz_gpu_commands_resolve_texture(device, list, &request, &refusal);
        if ((khaoz_gpu_reason)refusal.reason == KHAOZ_GPU_REASON_RESOLVE_SHAPE)
            throw new GpuTextureTransferArgumentException(GpuTextureTransferRefusal.ResolveShapeMismatch,
                NativeGpuApi.Message(command), nameof(destination))
            {
                SourceWidth = source.Width,
                SourceHeight = source.Height,
                SourceSampleCount = source.SampleCount,
                SourceFormat = source.Format,
                SourceIsStaging = source.IsStaging,
                DestinationWidth = destination.Width,
                DestinationHeight = destination.Height,
                DestinationSampleCount = destination.SampleCount,
                DestinationFormat = destination.Format,
                DestinationIsStaging = destination.IsStaging,
            };
        Check(status, in refusal, command, refusal.subject == request.destination ? nameof(dst) : nameof(src), "texture");
    }

    public void GenerateMipmaps(IGpuTexture texture)
    {
        const string command = nameof(GenerateMipmaps);
        ulong device = Owner.RequireHandle();
        ulong list = RequireRecording(command, device);
        ulong target = Resource<CppMetalTexture>(texture, nameof(texture), "texture", command);
        khaoz_gpu_refusal refusal;
        int status = khaoz_gpu_commands_generate_mipmaps(device, list, target, &refusal);
        if ((khaoz_gpu_reason)refusal.reason == KHAOZ_GPU_REASON_MIP_CHAIN_REQUIRED)
            throw new GpuTextureTransferArgumentException(GpuTextureTransferRefusal.MipChainRequired,
                NativeGpuApi.Message(command), nameof(texture))
            {
                MipLevels = refusal.invalid_value,
                IsStaging = refusal.required_usage != 0,
                NativeHandleMissing = refusal.binding != 0,
            };
        Check(status, in refusal, command, nameof(texture), "texture");
    }
}
