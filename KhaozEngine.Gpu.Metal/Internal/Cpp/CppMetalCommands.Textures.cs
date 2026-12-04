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
        ulong source = Resource<CppMetalTexture>(src, nameof(src), "texture", command);
        ulong destination = Resource<CppMetalTexture>(dst, nameof(dst), "texture", command);
        khaoz_gpu_refusal refusal;
        int status = khaoz_gpu_commands_copy_texture(device, list, source, destination, null, &refusal);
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
