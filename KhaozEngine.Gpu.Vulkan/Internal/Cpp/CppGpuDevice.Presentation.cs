using KhaozEngine.Native.Interop;
using static KhaozEngine.Gpu.Vulkan.Internal.Cpp.CppGpuCall;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Gpu.Vulkan.Internal.Cpp;

internal sealed unsafe partial class CppGpuDevice
{
    internal khaoz_gpu_presentation_snapshot ReadPresentation()
    {
        var snapshot = new khaoz_gpu_presentation_snapshot
        {
            size = (uint)sizeof(khaoz_gpu_presentation_snapshot),
            version = KHAOZ_GPU_DESCRIPTOR_VERSION,
        };
        khaoz_gpu_refusal refusal;
        Check(khaoz_gpu_device_read_presentation(Handle, &snapshot, &refusal), in refusal, nameof(SwapchainFramebuffer));
        return snapshot;
    }
}

internal sealed class CppGpuPresentationFramebuffer : IGpuFramebuffer
{
    readonly CppGpuDevice _owner;
    readonly ulong _handle;

    internal CppGpuPresentationFramebuffer(CppGpuDevice owner, in khaoz_gpu_presentation_snapshot snapshot)
    {
        _owner = owner;
        _handle = snapshot.framebuffer;
        Outputs = new(null, (GpuPixelFormat)snapshot.format);
    }

    internal ulong Handle
    {
        get
        {
            _ = _owner.Handle;
            return _handle;
        }
    }

    public GpuOutputDescription Outputs { get; }
    public uint Width => _owner.ReadPresentation().width;
    public uint Height => _owner.ReadPresentation().height;
    public void Dispose() { }
}
