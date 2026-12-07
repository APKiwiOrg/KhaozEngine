using KhaozEngine.Native.Interop;
using static KhaozEngine.Gpu.Metal.Internal.Cpp.CppMetalCall;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_gpu_presentation_flag;

namespace KhaozEngine.Gpu.Metal.Internal.Cpp;

internal sealed unsafe partial class CppMetalDevice
{
    CppMetalPresentationFramebuffer? _presentation;

    public IGpuFramebuffer? SwapchainFramebuffer => _presentation;

    public bool SyncToVerticalBlank
    {
        get => _presentation is null ? _syncToVerticalBlank
            : (ReadPresentation().flags & (uint)KHAOZ_GPU_PRESENTATION_VSYNC) != 0;
        set => _syncToVerticalBlank = value;
    }

    public void ResizeSwapchain(uint w, uint h) { }

    public void Present()
    {
        ulong device = RequireHandle();
        if (_presentation is null) return;
        khaoz_gpu_refusal refusal;
        Check(khaoz_gpu_device_frame_boundary(device, &refusal), in refusal, nameof(Present));
    }

    internal void InitializePresentation()
    {
        var snapshot = ReadPresentation();
        if (snapshot.framebuffer == 0)
            throw new System.InvalidOperationException("The Metal window fixture did not publish a framebuffer.");
        _presentation = new(this, in snapshot);
    }

    internal khaoz_gpu_presentation_snapshot ReadPresentation()
    {
        var snapshot = new khaoz_gpu_presentation_snapshot
        {
            size = (uint)sizeof(khaoz_gpu_presentation_snapshot),
            version = KHAOZ_GPU_DESCRIPTOR_VERSION,
        };
        khaoz_gpu_refusal refusal;
        Check(khaoz_gpu_device_read_presentation(RequireHandle(), &snapshot, &refusal), in refusal,
            nameof(ReadPresentation));
        return snapshot;
    }
}

internal sealed class CppMetalPresentationFramebuffer(CppMetalDevice owner, in khaoz_gpu_presentation_snapshot snapshot)
    : CppMetalFramebuffer(owner, snapshot.framebuffer, snapshot.width, snapshot.height,
        new GpuOutputDescription(null, [(GpuPixelFormat)snapshot.format]))
{
    public override uint Width => Owner.ReadPresentation().width;
    public override uint Height => Owner.ReadPresentation().height;
    public override void Dispose() { }
}
