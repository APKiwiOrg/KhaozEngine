using System;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Gpu.Metal.Internal.Cpp.CppMetalCall;
using static KhaozEngine.Gpu.Metal.Internal.Cpp.CppMetalResource;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_gpu_reason;

namespace KhaozEngine.Gpu.Metal.Internal.Cpp;

internal unsafe partial class CppMetalDevice
{
    void IGpuCloseDrain.DrainForClose() => DrainForClose(ulong.MaxValue, deferDeviceLoss: _presentation is not null);

    internal void DrainForClose(ulong timeoutNanoseconds, bool deferDeviceLoss = false)
    {
        khaoz_gpu_refusal refusal;
        int status = khaoz_gpu_device_drain_for_close(RequireHandle(), timeoutNanoseconds, &refusal);
        // Definitive Cocoa close reports the latched device fault after restoring the host.
        if (!deferDeviceLoss || !IsLost(in refusal))
            Check(status, in refusal, nameof(IGpuCloseDrain.DrainForClose));
    }

    public void WaitForIdle()
    {
        ulong device = HandleOrZero;
        if (device == 0) return;
        khaoz_gpu_refusal refusal;
        uint completed;
        int status = khaoz_gpu_device_wait(device, ulong.MaxValue, &completed, &refusal);
        if (HandleOrZero != 0 && !IsLost(in refusal))
            Check(status, in refusal, nameof(WaitForIdle));
    }

    public void Submit(IGpuCommandList cl) => SubmitCore(cl, default, nameof(cl));

    public void Submit(IGpuCommandList cl, IGpuFence fence)
    {
        ArgumentNullException.ThrowIfNull(fence);
        SubmitCore(cl, MemoryMarshal.CreateReadOnlySpan(in fence, 1), nameof(fence));
    }

    public void Submit(IGpuCommandList cl, ReadOnlySpan<IGpuFence> completions)
    {
        GpuCompletionFences.Validate(completions);
        SubmitCore(cl, completions, nameof(completions));
    }

    void SubmitCore(IGpuCommandList cl, ReadOnlySpan<IGpuFence> completions, string parameter)
    {
        ulong device = RequireHandle();
        ulong commands = Require<CppMetalCommands>(cl, nameof(cl), "command list", nameof(Submit))
            .RequireOwner(this, nameof(Submit), nameof(cl));
        Span<ulong> fences = completions.Length <= 8 ? stackalloc ulong[completions.Length] : new ulong[completions.Length];
        for (int i = 0; i < completions.Length; i++)
            fences[i] = Require<CppMetalFence>(completions[i], parameter, "fence", nameof(Submit))
                .RequireOwner(this, nameof(Submit), parameter);

        khaoz_gpu_refusal refusal;
        fixed (ulong* handles = fences)
        {
            int status = khaoz_gpu_submit(device, commands, handles, (uint)fences.Length, &refusal);
            Check(status, in refusal, nameof(Submit), refusal.subject == commands ? nameof(cl) : parameter);
        }
    }

    public void UpdateBuffer<T>(IGpuBuffer b, uint offsetBytes, ReadOnlySpan<T> data) where T : unmanaged
        => WriteBuffer(b, offsetBytes, MemoryMarshal.AsBytes(data));

    public void UpdateBuffer<T>(IGpuBuffer b, uint offsetBytes, T[] data) where T : unmanaged
    {
        ArgumentNullException.ThrowIfNull(data);
        WriteBuffer(b, offsetBytes, MemoryMarshal.AsBytes<T>(data));
    }

    public void UpdateBuffer<T>(IGpuBuffer b, uint offsetBytes, in T data) where T : unmanaged
        => UpdateBuffer(b, offsetBytes, MemoryMarshal.CreateReadOnlySpan(in data, 1));

    void WriteBuffer(IGpuBuffer b, uint offsetBytes, ReadOnlySpan<byte> data)
    {
        ulong device = RequireHandle();
        var target = Require<CppMetalBuffer>(b, nameof(b), "buffer", nameof(UpdateBuffer));
        ulong buffer = target.RequireOwner(this, nameof(UpdateBuffer), nameof(b));
        target.RequireWindow(offsetBytes, (uint)data.Length);
        khaoz_gpu_refusal refusal;
        fixed (byte* first = data)
        {
            int status = khaoz_gpu_buffer_update(device, buffer, offsetBytes, first, (uint)data.Length, &refusal);
            if (!IsLost(in refusal)) Check(status, in refusal, nameof(UpdateBuffer), nameof(b), "buffer");
        }
    }

    public MappedData Map(IGpuBuffer staging, GpuMapMode mode)
    {
        ulong device = RequireHandle();
        var target = Require<CppMetalBuffer>(staging, nameof(staging), "buffer", nameof(Map));
        ulong buffer = target.RequireOwner(this, nameof(Map), nameof(staging));
        khaoz_gpu_refusal refusal;
        void* data;
        Check(khaoz_gpu_buffer_map(device, buffer, (uint)mode, &data, &refusal),
            in refusal, nameof(Map), nameof(staging), "buffer");
        return new MappedData((nint)data, target.SizeInBytes, target.SizeInBytes);
    }

    public void Unmap(IGpuBuffer staging)
    {
        ulong device = RequireHandle();
        var target = Require<CppMetalBuffer>(staging, nameof(staging), "buffer", nameof(Unmap));
        khaoz_gpu_refusal refusal;
        Check(khaoz_gpu_buffer_unmap(device, target.RequireOwner(this, nameof(Unmap), nameof(staging)), &refusal),
            in refusal, nameof(Unmap), nameof(staging), "buffer");
    }

    public bool TryReadBuffer(IGpuBuffer staging, IGpuFence completion, uint offsetBytes, Span<byte> destination)
    {
        ulong device = RequireHandle();
        ArgumentNullException.ThrowIfNull(staging);
        ulong fence = Require<CppMetalFence>(completion, nameof(completion), "fence", nameof(TryReadBuffer))
            .RequireOwner(this, nameof(TryReadBuffer), nameof(completion));
        var target = Require<CppMetalBuffer>(staging, nameof(staging), "buffer", nameof(TryReadBuffer));
        ulong buffer = target.RequireOwner(this, nameof(TryReadBuffer), nameof(staging));
        khaoz_gpu_refusal refusal;
        uint completed;
        fixed (byte* data = destination)
        {
            int status = khaoz_gpu_buffer_try_read(device, buffer, fence, offsetBytes, data,
                (uint)destination.Length, &completed, &refusal);
            if (IsLost(in refusal))
                throw new ObjectDisposedException(nameof(CppMetalDevice), NativeGpuApi.Message(nameof(TryReadBuffer)));
            if (refusal.reason is (uint)KHAOZ_GPU_REASON_RANGE or (uint)KHAOZ_GPU_REASON_ALIGNMENT)
                GpuReadWindow.Require(target.SizeInBytes, offsetBytes, destination.Length);
            Check(status, in refusal, nameof(TryReadBuffer), refusal.subject == fence ? nameof(completion) : nameof(staging),
                "buffer");
        }
        return completed != 0;
    }

    internal void ReleaseChild(ulong child)
    {
        ulong device = HandleOrZero;
        if (device == 0) return;
        khaoz_gpu_refusal refusal;
        int status = khaoz_gpu_resource_destroy(device, child, &refusal);
        if (refusal.reason != (uint)KHAOZ_GPU_REASON_STALE)
            Check(status, in refusal, nameof(Dispose));
    }
}
