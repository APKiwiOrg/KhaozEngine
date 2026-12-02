using KhaozEngine.Native.Interop;
using static KhaozEngine.Gpu.Vulkan.Internal.Cpp.CppGpuCall;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Gpu.Vulkan.Internal.Cpp;

internal sealed unsafe partial class CppGpuCommands
{
    public void ResolveTexture(IGpuTexture src, IGpuTexture dst) => ResolveTexture(src, dst, preserveSource: false);

    public void ResolveTexture(IGpuTexture src, IGpuTexture dst, bool preserveSource)
    {
        const string operation = nameof(ResolveTexture);
        if (!Owner.SupportsExplicitResolve)
            throw Unsupported(operation, Owner.Capabilities.DeviceName);

        var source = CppGpuTexture.RequireOperand(src, "a native Vulkan multisample resolve");
        var destination = CppGpuTexture.RequireOperand(dst, "a native Vulkan multisample resolve");
        var request = new khaoz_gpu_texture_resolve_desc
        {
            size = (uint)sizeof(khaoz_gpu_texture_resolve_desc),
            version = KHAOZ_GPU_DESCRIPTOR_VERSION,
            source = source.Handle,
            destination = destination.Handle,
            preserve_source = preserveSource ? 1u : 0u,
        };
        khaoz_gpu_refusal refusal;
        int status = khaoz_gpu_commands_resolve_texture(Owner.Handle, Handle, &request, &refusal);
        if (NativeGpuApi.IsUnsupported(status, in refusal))
            throw Unsupported(operation, Owner.Capabilities.DeviceName);
        if (refusal.reason == (uint)khaoz_gpu_reason.KHAOZ_GPU_REASON_RESOLVE_SHAPE)
            throw NativeGpuResolveRefusal.ShapeMismatch(Message(operation),
                (source, source.Usage), (destination, destination.Usage));
        CheckRendering(status, in refusal, operation, "This command",
            refusal.subject == request.destination ? nameof(dst) : nameof(src), "texture");
    }
}
