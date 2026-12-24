using System;
using System.Threading;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Gpu.Vulkan.Internal.Cpp.CppGpuCall;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Gpu.Vulkan.Internal.Cpp;

internal abstract unsafe class CppGpuResource(CppGpuDevice owner, ulong handle, string kind, bool ownsResource = true) : IDisposable
{
    ulong _handle = handle;

    protected CppGpuDevice Owner { get; } = owner;
    protected ulong HandleOrZero => Volatile.Read(ref _handle);
    internal bool IsReleased => HandleOrZero == 0;
    internal ulong Handle
    {
        get
        {
            ulong handle = HandleOrZero;
            return handle != 0 ? handle : throw Disposed("GPU operation", kind, "The GPU resource is disposed.");
        }
    }

    protected void Check(int status, in khaoz_gpu_refusal refusal, string operation, string? paramName = null,
        string kind = "buffer") => Owner.Check(status, in refusal, operation, paramName, kind);

    internal static T Require<T>(object resource, string paramName, string operation, string? resourceKind = null)
        where T : CppGpuResource
    {
        ArgumentNullException.ThrowIfNull(resource, paramName);
        return resource as T ?? throw new GpuResourceOwnershipArgumentException(GpuResourceOwnershipRefusal.ForeignBackend,
            "The resource is not part of the native Vulkan candidate.", paramName)
        {
            ExpectedBackend = GpuBackendKind.VulkanNative,
            ActualType = resource.GetType(),
            ExpectedType = typeof(T),
            ResourceKind = resourceKind,
            Context = operation,
        };
    }

    public void Dispose()
    {
        if (!ownsResource) return;
        lock (Owner.Lifetime)
        {
            if (_handle == 0) return;
            Owner.ReleaseChild(_handle);
            Volatile.Write(ref _handle, 0);
        }
    }
}

internal sealed class CppGpuBuffer(CppGpuDevice owner, ulong handle, uint size)
    : CppGpuResource(owner, handle, "buffer"), IGpuBuffer
{
    public uint SizeInBytes { get; } = size;

    internal void RequireWindow(uint offset, uint length, string paramName, string side)
    {
        if (offset <= SizeInBytes && length <= SizeInBytes - offset) return;
        throw new GpuBufferTransferRangeException(GpuBufferTransferRefusal.WindowOutsideBuffer,
            paramName, length, "The byte range exceeds the buffer.")
        {
            Side = side,
            OffsetBytes = offset,
            SizeBytes = length,
            BufferBytes = SizeInBytes,
        };
    }
}

internal sealed unsafe class CppGpuFence(CppGpuDevice owner, ulong handle)
    : CppGpuResource(owner, handle, "fence"), IGpuFence
{
    public bool Signaled
    {
        get
        {
            if (Owner.IsDisposed) return true;
            uint signaled;
            khaoz_gpu_refusal refusal;
            Check(khaoz_gpu_fence_signaled(Owner.Handle, Handle, &signaled, &refusal), in refusal, nameof(Signaled));
            return signaled != 0;
        }
    }

    public void Reset()
    {
        if (Owner.IsDisposed) return;
        khaoz_gpu_refusal refusal;
        Check(khaoz_gpu_fence_reset(Owner.Handle, Handle, &refusal), in refusal, nameof(Reset));
    }
}
