using System;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using KhaozEngine.Gpu.Metal.Internal.ObjC;
using KhaozEngine.Native.Interop;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

[SupportedOSPlatform("macos")]
internal sealed unsafe class MetalWindowFrameFixture : IDisposable
{
    internal const uint Width = 32, Height = 24, ReadbackPitch = 256;

    readonly nint _library = NativeLibraryGate.Require();
    readonly CAMetalLayer _layer;

    internal MetalWindowFrameFixture()
    {
        var create = (delegate* unmanaged[Cdecl]<nint>)Export("khaoz_test_metal_new_layer");
        _layer = new(create());
    }

    internal CppMetalDevice Open(bool? split = null, bool vsync = true)
    {
        Assert.False(_layer.IsNull);
        var request = new GpuWindowHostRequest(
            new(new GpuWindowHandle(GpuWindowKind.Cocoa, _layer.Handle, 0), Width, Height, vsync), DrawableAvailable: true);

        if (split is null)
        {
            var create = (delegate* unmanaged[Cdecl]<khaoz_gpu_device_windowed_desc*, ulong*, khaoz_gpu_refusal*, int>)
                Export("khaoz_test_open_metal_layer");
            return (CppMetalDevice)CppMetalWindowedDevice.OpenFixture(in request, (desc, token, error) =>
                create(desc, token, error)).Device;
        }
        var readable = (delegate* unmanaged[Cdecl]<khaoz_gpu_device_windowed_desc*, ulong*, khaoz_gpu_refusal*, uint, int>)
            Export("khaoz_test_open_metal_readback_layer");
        return (CppMetalDevice)CppMetalWindowedDevice.OpenFixture(in request, (desc, token, error) =>
            readable(desc, token, error, split.Value ? 1u : 0u)).Device;
    }

    internal CppMetalDevice OpenAttached(nint cocoaWindow, uint width, uint height)
    {
        var request = new GpuWindowHostRequest(
            new(new GpuWindowHandle(GpuWindowKind.Cocoa, cocoaWindow, 0), width, height, true), DrawableAvailable: false);
        var create = (delegate* unmanaged[Cdecl]<khaoz_gpu_device_windowed_desc*, ulong*, khaoz_gpu_refusal*, int>)
            Export("khaoz_test_open_metal_window");
        return (CppMetalDevice)CppMetalWindowedDevice.OpenFixture(in request, (desc, token, error) =>
            create(desc, token, error)).Device;
    }

    internal void RefuseRegistryDetach()
        => ((delegate* unmanaged[Cdecl]<void>)Export("khaoz_test_metal_refuse_registry_detach"))();

    internal void Fault(CppMetalDevice device, int code)
        => ((delegate* unmanaged[Cdecl]<ulong, int, void>)Export("khaoz_test_metal_fault_device"))(device.Identity, code);

    internal CAMetalLayer Layer => _layer;

    internal void HoldDrawableForReuse()
    {
        var hold = (delegate* unmanaged[Cdecl]<nint, uint>)Export("khaoz_test_metal_hold_drawable_for_reuse");
        Assert.Equal(1u, hold(_layer.Handle));
    }

    internal void SupplyReadableDrawable()
    {
        var supply = (delegate* unmanaged[Cdecl]<nint, uint>)Export("khaoz_test_metal_supply_readable_drawable");
        Assert.Equal(1u, supply(_layer.Handle));
    }

    internal nuint AcquiredDrawableTexture()
        => ((delegate* unmanaged[Cdecl]<nint, nuint>)Export("khaoz_test_metal_acquired_drawable_texture"))(_layer.Handle);

    internal bool TraceActiveAtPresent()
        => ((delegate* unmanaged[Cdecl]<nint, uint>)Export("khaoz_test_metal_trace_active_at_present"))(
            _layer.Handle) != 0;

    internal void PresentWithCallback(CppMetalDevice device, Action callback)
    {
        var register = (delegate* unmanaged[Cdecl]<nint, delegate* unmanaged[Cdecl]<nint, void>, nint, void>)
            Export("khaoz_test_metal_on_before_present");
        ExceptionDispatchInfo? failure = null;
        var context = GCHandle.Alloc((Action)(() =>
        {
            try { callback(); }
            catch (Exception error) { failure = ExceptionDispatchInfo.Capture(error); }
        }));
        try
        {
            register(_layer.Handle, &InvokeCallback, GCHandle.ToIntPtr(context));
            device.Present();
            failure?.Throw();
        }
        finally
        {
            register(_layer.Handle, null, 0);
            context.Free();
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void InvokeCallback(nint context) => ((Action)GCHandle.FromIntPtr(context).Target!)();

    internal nuint RecordingBuffer(CppMetalDevice device, IGpuCommandList commands)
    {
        var read = (delegate* unmanaged[Cdecl]<ulong, ulong, nuint*, khaoz_gpu_refusal*, int>)
            Export("khaoz_test_metal_recording_buffer");
        nuint buffer;
        khaoz_gpu_refusal failure;
        Check(read(device.Identity, CommandToken(commands), &buffer, &failure), in failure, nameof(RecordingBuffer));
        return buffer;
    }

    internal (ulong Drawable, nuint Queue) RecordedDrawable(CppMetalDevice device, IGpuCommandList commands)
    {
        var read = (delegate* unmanaged[Cdecl]<ulong, ulong, DrawableBinding*, khaoz_gpu_refusal*, int>)
            Export("khaoz_test_metal_recorded_drawable");
        DrawableBinding value;
        khaoz_gpu_refusal failure;
        Check(read(device.Identity, CommandToken(commands), &value, &failure), in failure, nameof(RecordedDrawable));
        return (value.Drawable, value.Queue);
    }

    internal (ulong Drawable, nuint Queue) ScheduledPresent()
    {
        var read = (delegate* unmanaged[Cdecl]<nint, DrawableBinding*, void>)
            Export("khaoz_test_metal_scheduled_present");
        DrawableBinding value;
        read(_layer.Handle, &value);
        return (value.Drawable, value.Queue);
    }

    internal CommandHold HoldPresent()
    {
        var hold = (delegate* unmanaged[Cdecl]<nint, nint>)Export("khaoz_test_metal_hold_present");
        nint gate = hold(_layer.Handle);
        Assert.NotEqual(nint.Zero, gate);
        return Hold(gate);
    }

    internal void WaitForWriter(CppMetalDevice device)
    {
        var wait = (delegate* unmanaged[Cdecl]<ulong, khaoz_gpu_refusal*, int>)Export("khaoz_test_metal_wait_writer");
        khaoz_gpu_refusal failure;
        Check(wait(device.Identity, &failure), in failure, nameof(WaitForWriter));
    }

    internal ulong FenceValue(CppMetalDevice device, IGpuFence fence)
    {
        var read = (delegate* unmanaged[Cdecl]<ulong, ulong, ulong*, khaoz_gpu_refusal*, int>)
            Export("khaoz_test_metal_fence_value");
        ulong value;
        khaoz_gpu_refusal failure;
        Check(read(device.Identity, ((CppMetalFence)fence).RequireHandle(nameof(FenceValue)), &value, &failure),
            in failure, nameof(FenceValue));
        return value;
    }

    internal PresentationReceipt Receipt(CppMetalDevice device)
    {
        var read = (delegate* unmanaged[Cdecl]<ulong, PresentationReceipt*, khaoz_gpu_refusal*, int>)
            Export("khaoz_test_metal_read_present");
        PresentationReceipt value;
        khaoz_gpu_refusal failure;
        Check(read(device.Identity, &value, &failure), in failure, nameof(Receipt));
        return value;
    }

    internal void WaitForPresentBuffer(CppMetalDevice device)
    {
        var wait = (delegate* unmanaged[Cdecl]<ulong, khaoz_gpu_refusal*, int>)Export("khaoz_test_metal_wait_present");
        khaoz_gpu_refusal failure;
        Check(wait(device.Identity, &failure), in failure, nameof(WaitForPresentBuffer));
    }

    internal void CopyDrawable(CppMetalDevice device, IGpuCommandList commands, IGpuBuffer destination)
    {
        var copy = (delegate* unmanaged[Cdecl]<ulong, ulong, ulong, khaoz_gpu_refusal*, int>)
            Export("khaoz_test_metal_copy_drawable");
        khaoz_gpu_refusal failure;
        Check(copy(device.Identity, CommandToken(commands), ((CppMetalBuffer)destination).RequireHandle(nameof(CopyDrawable)),
            &failure), in failure, nameof(CopyDrawable));
    }

    internal CommandHold HoldCommands(CppMetalDevice device, IGpuCommandList commands)
    {
        var hold = (delegate* unmanaged[Cdecl]<ulong, ulong, nint*, khaoz_gpu_refusal*, int>)
            Export("khaoz_test_metal_hold_commands");
        nint token;
        khaoz_gpu_refusal failure;
        Check(hold(device.Identity, CommandToken(commands), &token, &failure), in failure, nameof(HoldCommands));
        return Hold(token);
    }

    CommandHold Hold(nint token)
        => new(token, (delegate* unmanaged[Cdecl]<nint, void>)Export("khaoz_test_metal_release_commands"));

    nint Export(string name) => NativeLibrary.GetExport(_library, name);

    static void Check(int status, in khaoz_gpu_refusal refusal, string operation)
        => CppMetalCall.Check(status, in refusal, operation);

    internal static ulong CommandToken(IGpuCommandList list)
        => ((CppMetalCommands)list).RequireHandle(nameof(CommandToken));

    public void Dispose() => _layer.Release();

    [StructLayout(LayoutKind.Sequential)]
    struct DrawableBinding
    {
        internal ulong Drawable;
        internal nuint Queue;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PresentationReceipt
    {
        internal ulong Frame, Drawable, Writer, ReportedDrawable;
        internal double PresentedTime;
        internal uint RenderCompleted, PresentBufferCompleted, PresentedCallback;
    }

    internal sealed class CommandHold(nint token, delegate* unmanaged[Cdecl]<nint, void> release) : IDisposable
    {
        nint _token = token;

        public void Dispose()
        {
            if (_token == 0) return;
            release(_token);
            _token = 0;
        }
    }
}
