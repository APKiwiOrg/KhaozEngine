using KhaozEngine.Native.Interop;
using static KhaozEngine.Gpu.Metal.Internal.Cpp.CppMetalCall;
using static KhaozEngine.Gpu.Metal.MetalCandidateOperationRefusal;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_gpu_reason;

namespace KhaozEngine.Gpu.Metal.Internal.Cpp;

internal sealed unsafe partial class CppMetalCommands
{
    public void CopyTexture(IGpuTexture src, IGpuTexture dst)
    {
        const string command = nameof(CopyTexture);
        ulong device = Owner.RequireHandle();
        ulong list = RequireRecording(command, device);
        var sourceTexture = RequireResource<CppMetalTexture>(src, nameof(src), "texture", command);
        ulong source = sourceTexture.RequireOwner(Owner, command, nameof(src));
        var destinationTexture = RequireResource<CppMetalTexture>(dst, nameof(dst), "texture", command);
        ulong destination = destinationTexture.RequireOwner(Owner, command, nameof(dst));
        khaoz_gpu_refusal refusal;
        int status = khaoz_gpu_commands_copy_texture(device, list, source, destination, null, &refusal);
        if ((khaoz_gpu_reason)refusal.reason == KHAOZ_GPU_REASON_RANGE
            && refusal.subject == destination && refusal.expected_owner == source)
            throw new GpuTextureTransferArgumentException(GpuTextureTransferRefusal.TextureShapeMismatch,
                NativeGpuApi.Message(command), nameof(destination))
            {
                SourceWidth = src.Width,
                SourceHeight = src.Height,
                SourceSampleCount = src.SampleCount,
                SourceFormat = src.Format,
                SourceMipLevels = src.MipLevels,
                SourceArrayLayers = sourceTexture.ArrayLayers,
                DestinationWidth = dst.Width,
                DestinationHeight = dst.Height,
                DestinationSampleCount = dst.SampleCount,
                DestinationFormat = dst.Format,
                DestinationMipLevels = dst.MipLevels,
                DestinationArrayLayers = destinationTexture.ArrayLayers,
            };
        if (NativeGpuApi.IsUnsupported(status, in refusal))
            throw Unsupported(TextureTransferNotImplemented, command);
        Check(status, in refusal, command, refusal.subject == destination ? nameof(dst) : nameof(src), "texture");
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
