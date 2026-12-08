using KhaozEngine.Native.Interop;
using static KhaozEngine.Gpu.Vulkan.Internal.Cpp.CppGpuCall;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_gpu_presentation_field;

namespace KhaozEngine.Gpu.Vulkan.Internal.Cpp;

internal unsafe partial class CppGpuDevice
{
    volatile bool _syncToVerticalBlank;

    public bool SyncToVerticalBlank
    {
        get => _syncToVerticalBlank;
        set
        {
            lock (Lifetime)
            {
                if (_syncToVerticalBlank == value) return;
                if (SwapchainFramebuffer is not null)
                    ConfigurePresentation(KHAOZ_GPU_PRESENTATION_FIELD_VSYNC, nameof(SyncToVerticalBlank), vsync: value);
                _syncToVerticalBlank = value;
            }
        }
    }

    public void ResizeSwapchain(uint w, uint h)
    {
        if (SwapchainFramebuffer is not null)
            ConfigurePresentation(KHAOZ_GPU_PRESENTATION_FIELD_EXTENT, nameof(ResizeSwapchain), w, h);
    }

    protected void ConfigurePresentation(khaoz_gpu_presentation_field field, string operation, uint width = 0, uint height = 0,
        bool vsync = false, bool capture = false)
    {
        var request = new khaoz_gpu_presentation_config
        {
            size = (uint)sizeof(khaoz_gpu_presentation_config),
            version = KHAOZ_GPU_DESCRIPTOR_VERSION,
            fields = (uint)field,
            width = width,
            height = height,
            vsync = vsync ? 1u : 0u,
            capture = capture ? 1u : 0u,
        };
        khaoz_gpu_refusal refusal;
        Check(khaoz_gpu_device_configure_presentation(Handle, &request, &refusal), in refusal, operation);
    }

    internal khaoz_gpu_presentation_snapshot_v2 ReadPresentationObservation()
    {
        var snapshot = new khaoz_gpu_presentation_snapshot_v2();
        snapshot.legacy.size = (uint)sizeof(khaoz_gpu_presentation_snapshot_v2);
        snapshot.legacy.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
        khaoz_gpu_refusal refusal;
        Check(khaoz_gpu_device_read_presentation(Handle, &snapshot.legacy, &refusal), in refusal,
            nameof(ReadPresentationObservation));
        return snapshot;
    }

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

internal sealed class CppGpuPresentationFramebuffer : IGpuFramebuffer, INativeGpuToken
{
    readonly CppGpuDevice _owner;
    readonly ulong _handle;

    ulong INativeGpuToken.NativeToken => _owner.IsDisposed ? 0 : _handle;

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
