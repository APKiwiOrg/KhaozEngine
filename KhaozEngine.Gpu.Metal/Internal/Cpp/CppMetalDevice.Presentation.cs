using System;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Gpu.Metal.Internal.Cpp.CppMetalCall;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_gpu_presentation_field;
using static KhaozEngine.Native.Interop.khaoz_gpu_presentation_flag;

namespace KhaozEngine.Gpu.Metal.Internal.Cpp;

internal unsafe partial class CppMetalDevice
{
    CppMetalPresentationFramebuffer? _presentation;
    int _presentationOwnerThread;
    bool _presentationDisposing;

    bool IGpuWindowHostClose.RequiresHostClose => _presentation is not null;

    public IGpuFramebuffer? SwapchainFramebuffer => _presentation;

    public bool SyncToVerticalBlank
    {
        get => _syncToVerticalBlank;
        set
        {
            if (_presentation is null)
            {
                _syncToVerticalBlank = value;
                return;
            }

            lock (_lifetime)
            {
                if (_syncToVerticalBlank == value) return;
                ConfigurePresentation(KHAOZ_GPU_PRESENTATION_FIELD_VSYNC, nameof(SyncToVerticalBlank), vsync: value);
                _syncToVerticalBlank = value;
            }
        }
    }

    public void ResizeSwapchain(uint w, uint h)
    {
        if (_presentation is not null)
            ConfigurePresentation(KHAOZ_GPU_PRESENTATION_FIELD_EXTENT, nameof(ResizeSwapchain), w, h);
    }

    protected void ConfigurePresentation(khaoz_gpu_presentation_field field, string operation,
        uint width = 0, uint height = 0, bool vsync = false, bool capture = false)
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
        Check(khaoz_gpu_device_configure_presentation(RequireHandle(), &request, &refusal), in refusal, operation);
    }

    public virtual void Present() => RequireLive();

    internal void InitializePresentation()
    {
        var snapshot = ReadPresentation();
        if (snapshot.framebuffer == 0)
            throw new InvalidOperationException("The Metal window device did not publish a framebuffer.");
        _syncToVerticalBlank = (snapshot.flags & (uint)KHAOZ_GPU_PRESENTATION_VSYNC) != 0;
        _presentationOwnerThread = Environment.CurrentManagedThreadId;
        _presentation = new(this, in snapshot);
    }

    void DisposePresentation(Action? beforeDestroy)
    {
        lock (_lifetime)
        {
            if (!_presentationDisposing && _handle == 0)
            {
                _failedClose = null;
                return;
            }
            if (Environment.CurrentManagedThreadId != _presentationOwnerThread)
                throw new MetalPresentationException(MetalPresentationRefusal.OwnerThreadRequired, nameof(Dispose),
                    "Cocoa presentation requires the AppKit main thread.") { CloseRefusal = GpuCloseRefusal.OwnerThreadRequired };
            if (_presentationDisposing)
                throw new MetalPresentationException(MetalPresentationRefusal.QueueBusy, nameof(Dispose),
                    "The Metal window device is already closing.")
                { SubjectHandle = Identity, CloseRefusal = GpuCloseRefusal.DeviceBusy };
            _presentationDisposing = true;
        }

        try { Destroy(beforeDestroy); }
        finally
        {
            lock (_lifetime)
                _presentationDisposing = false;
        }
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
