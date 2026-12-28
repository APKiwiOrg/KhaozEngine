using System;
using System.Runtime.InteropServices;
using System.Threading;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Render3D.Internal;

internal sealed unsafe partial class NativeRendererHandle : SafeHandle
{
    readonly Thread _owner = Thread.CurrentThread;
    readonly IGpuDevice _device;
    readonly ulong _deviceToken;
    readonly NativeHostOutput _output;

    private NativeRendererHandle(IGpuDevice device, ulong deviceToken, GpuOutputDescription output)
        : base(IntPtr.Zero, ownsHandle: true)
    {
        _device = device;
        _deviceToken = deviceToken;
        _output = new(output);
    }

    public override bool IsInvalid => handle == IntPtr.Zero;
    internal ulong Token => unchecked((ulong)handle);
    internal GpuBackendKind Backend => _device.Backend;

    internal static NativeRendererHandle Create(IGpuDevice device, GpuOutputDescription output, bool keepUploads = false)
    {
        if (device is not INativeGpuToken gpu)
            throw new NativeRendererException(NativeRendererRefusal.ProviderNotNative,
                "Native scene rendering requires a C++ candidate GPU provider.") { Backend = device.Backend };

        var backend = NativeBundlePrograms.DeclaredBackend(device.Backend);
        var owner = new NativeRendererHandle(device, gpu.NativeToken, output);
        var desc = new khaoz_render_renderer_desc
        {
            size = (uint)sizeof(khaoz_render_renderer_desc),
            version = KhaozNative.KHAOZ_RENDER_DESCRIPTOR_VERSION,
            device = owner._deviceToken,
            backend = (uint)backend,
            flags = keepUploads ? (uint)khaoz_render_renderer_flags.KHAOZ_RENDER_RENDERER_KEEPS_UPLOADS : 0,
        };
        owner._output.Declare(ref desc);
        try
        {
            ulong token;
            khaoz_render_refusal refusal;
            int status = KhaozNative.khaoz_render_renderer_create(&desc, &token, &refusal);
            new NativeRenderFailure(status, refusal, device.Backend).ThrowIfFailed();
            owner.SetHandle(unchecked((nint)token));
            return owner;
        }
        catch (Exception error) when (error is NativeLibraryUnavailableException or EntryPointNotFoundException)
        {
            owner.Dispose();
            throw new NativeRendererException(NativeRendererRefusal.NativeLibraryUnavailable,
                "The loaded native runtime does not provide the renderer.", error)
            { Backend = device.Backend, DeviceToken = desc.device };
        }
        finally
        {
            GC.KeepAlive(device);
        }
    }

    internal void RequireOwnerThread()
    {
        if (Thread.CurrentThread != _owner)
            throw CreateRefusal(NativeRendererRefusal.WrongThread, "Use the native renderer on its creating thread.");
    }

    internal void RegisterPrograms()
    {
        try
        {
            NativeBundlePrograms.Register(Token, Backend);
        }
        catch (Exception error) when (error is NativeLibraryUnavailableException or EntryPointNotFoundException)
        {
            throw new NativeRendererException(NativeRendererRefusal.NativeLibraryUnavailable,
                "The loaded native runtime does not provide renderer program registration.", error)
            { Backend = Backend, DeviceToken = _deviceToken, RendererToken = Token };
        }
    }

    internal khaoz_render_prepare_results Prepare(ReadOnlySpan<byte> packet)
    {
        ObjectDisposedException.ThrowIf(IsClosed, this);
        khaoz_render_prepare_results results;
        khaoz_render_refusal refusal;
        int status;
        fixed (byte* bytes = packet)
            status = KhaozNative.khaoz_render_prepare(Token, bytes, (uint)packet.Length, &results, &refusal);
        GC.KeepAlive(this);
        new NativeRenderFailure(status, refusal, Backend).ThrowIfFailed();
        return results;
    }

    internal bool ConfigureShadowLayout(int resolution, int cascadeCount)
    {
        RequireAssetOwner();
        var layout = new khaoz_render_shadow_layout { resolution = (uint)resolution, cascade_count = (uint)cascadeCount };
        try
        {
            khaoz_render_refusal refusal;
            int status = KhaozNative.khaoz_render_configure_shadow_layout(Token, &layout, &refusal);
            bool rejectedGraph = refusal.reason == (uint)khaoz_render_reason.KHAOZ_RENDER_REASON_RECORD_GPU_FAILURE
                && refusal.descriptor_value != (uint)khaoz_gpu_reason.KHAOZ_GPU_REASON_DEVICE_LOST;
            if (status == (int)khaoz_status_code.KHAOZ_ERROR_OUT_OF_MEMORY ||
                rejectedGraph || refusal.reason == (uint)khaoz_render_reason.KHAOZ_RENDER_REASON_SHADOW_LAYOUT)
                return false;
            new NativeRenderFailure(status, refusal, Backend).ThrowIfFailed();
            return true;
        }
        catch (Exception error) when (error is NativeLibraryUnavailableException or EntryPointNotFoundException)
        {
            throw new NativeRendererException(NativeRendererRefusal.NativeLibraryUnavailable,
                "The loaded native runtime does not provide directional atlas replacement.", error)
            { Backend = Backend, DeviceToken = _deviceToken, RendererToken = Token };
        }
        finally
        {
            GC.KeepAlive(this);
        }
    }

    internal int CopyPackedImage(khaoz_render_image_kind kind, Span<byte> destination)
    {
        ObjectDisposedException.ThrowIf(IsClosed, this);
        uint size;
        khaoz_render_refusal refusal;
        int status;
        fixed (byte* bytes = destination)
            status = KhaozNative.khaoz_render_copy_packed_image(Token, bytes, (uint)destination.Length, &size, (uint)kind, &refusal);
        GC.KeepAlive(this);
        new NativeRenderFailure(status, refusal, Backend).ThrowIfFailed();
        return checked((int)size);
    }

    internal int CopyRecordedDiagnostics(uint kind, Span<byte> destination)
    {
        ObjectDisposedException.ThrowIf(IsClosed, this);
        uint size;
        khaoz_render_refusal refusal;
        int status;
        fixed (byte* bytes = destination)
            status = KhaozNative.khaoz_render_copy_recorded_diagnostics(
                Token, bytes, (uint)destination.Length, &size, kind, &refusal);
        GC.KeepAlive(this);
        new NativeRenderFailure(status, refusal, Backend).ThrowIfFailed();
        return checked((int)size);
    }

    internal NativeRenderFailure Record(IGpuCommandList commands, IGpuFramebuffer target, bool measureTiming = false)
    {
        var (list, framebuffer) = RequireHostObjects(commands, target);
        khaoz_render_record_results results;
        khaoz_render_refusal refusal;
        uint flags = measureTiming ? (uint)khaoz_render_record_flags.KHAOZ_RENDER_RECORD_MEASURE_PASS_TIMINGS : 0;
        int status = KhaozNative.khaoz_render_record(Token, list, framebuffer, flags, &results, &refusal);
        (commands as IGpuCommandListNativeRecording)?.AfterNativeRecording();
        GC.KeepAlive(commands);
        GC.KeepAlive(target);
        GC.KeepAlive(this);
        return new(status, refusal, Backend) { RecordResults = results };
    }

    internal (ulong List, ulong Framebuffer) RequireHostObjects(IGpuCommandList commands, IGpuFramebuffer target)
    {
        ObjectDisposedException.ThrowIf(IsClosed, this);
        ulong list = BorrowToken(commands, nameof(commands));
        ulong framebuffer = BorrowToken(target, nameof(target));
        if (_output.Compare(target.Outputs) is { } mismatch)
            throw new NativeRendererException(NativeRendererRefusal.HostTargetMismatch,
                "The host framebuffer does not match the native renderer's output description.")
            {
                Backend = Backend, DeviceToken = _deviceToken, RendererToken = Token, HostTargetToken = framebuffer,
                HostCommandListToken = list, HostTargetField = mismatch.Field, HostColorAttachment = mismatch.ColorAttachment,
                Expected = mismatch.Expected, Actual = mismatch.Actual,
            };
        return (list, framebuffer);
    }

    ulong BorrowToken(object host, string parameter)
    {
        ulong token = (host as INativeGpuToken)?.NativeToken ?? 0;
        if (token != 0) return token;

        throw new NativeRendererException(NativeRendererRefusal.HostTokenUnavailable,
            $"The native renderer requires a live host token for {parameter}.")
        { Backend = Backend, RendererToken = Token, DeviceToken = _deviceToken, HostParameter = parameter };
    }

    internal NativeRendererException CreateRefusal(NativeRendererRefusal reason, string message,
        NativeRendererFeature? feature = null) =>
        new(reason, message) { Backend = Backend, DeviceToken = _deviceToken, RendererToken = Token, Feature = feature };

    protected override void Dispose(bool disposing)
    {
        if (disposing && !IsClosed && !IsInvalid)
        {
            RequireOwnerThread();
            khaoz_render_refusal refusal;
            int status = KhaozNative.khaoz_render_renderer_destroy(Token, &refusal);
            new NativeRenderFailure(status, refusal, Backend).ThrowIfFailed();
            SetHandleAsInvalid();
        }
        base.Dispose(disposing);
    }

    // The ABI only admits destruction on the creating thread, so a finalizer cannot release this token.
    protected override bool ReleaseHandle() =>
        Thread.CurrentThread == _owner && KhaozNative.khaoz_render_renderer_destroy(Token, null) == 0;
}
