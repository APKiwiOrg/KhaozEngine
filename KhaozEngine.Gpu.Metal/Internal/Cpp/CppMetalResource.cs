using System;
using System.Threading;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Gpu.Metal.Internal.Cpp.CppMetalCall;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_gpu_reason;

namespace KhaozEngine.Gpu.Metal.Internal.Cpp;

internal abstract class CppMetalResource(CppMetalDevice owner, ulong handle, string kind) : IDisposable
{
    ulong _handle = handle;

    protected CppMetalDevice Owner { get; } = owner;
    protected ulong HandleOrZero => Volatile.Read(ref _handle);
    internal bool IsDisposed => HandleOrZero == 0;

    protected void Check(int status, in khaoz_gpu_refusal refusal, string command, string? parameter = null,
        string kind = "device") => Owner.Check(status, in refusal, command, parameter, kind);

    internal ulong RequireHandle(string command)
    {
        ulong value = HandleOrZero;
        return value != 0 ? value : throw Released(command, kind, "The Metal resource has been released.");
    }

    /// <summary>The live handle of a resource that belongs to the device, otherwise zero.</summary>
    internal ulong HandleOn(CppMetalDevice device) => ReferenceEquals(Owner, device) ? HandleOrZero : 0;

    internal ulong RequireOwner(CppMetalDevice expected, string command, string parameter, string? context = null)
    {
        ulong value = RequireHandle(command);
        if (ReferenceEquals(Owner, expected)) return value;
        throw new GpuResourceOwnershipArgumentException(GpuResourceOwnershipRefusal.DifferentDevice,
            "The Metal resource was created on another device.", parameter)
        {
            Context = context ?? command,
            ExpectedBackend = GpuBackendKind.MetalNative,
            ActualType = GetType(),
            ResourceKind = kind,
            ResourceHandle = value,
            ExpectedOwner = expected.Identity,
            ActualOwner = Owner.Identity,
        };
    }

    internal static T Require<T>(object resource, string parameter, string kind, string command) where T : CppMetalResource
    {
        ArgumentNullException.ThrowIfNull(resource, parameter);
        return resource as T ?? throw new GpuResourceOwnershipArgumentException(
            GpuResourceOwnershipRefusal.ForeignBackend, "The resource belongs to another GPU provider.", parameter)
        {
            ExpectedBackend = GpuBackendKind.MetalNative,
            ActualType = resource.GetType(),
            ExpectedType = typeof(T),
            ResourceKind = kind,
            Context = command,
        };
    }

    internal static T RequireResource<T>(object? resource, string parameter, string kind, string command)
        where T : CppMetalResource
    {
        if (resource is null)
            throw new GpuResourceOwnershipArgumentException(GpuResourceOwnershipRefusal.MissingResource,
                "The Metal operation needs a resource.", parameter)
            {
                ExpectedBackend = GpuBackendKind.MetalNative,
                ExpectedType = typeof(T),
                ResourceKind = kind,
                Context = command,
            };
        return Require<T>(resource, parameter, kind, command);
    }

    public virtual void Dispose()
    {
        ulong value = Interlocked.Exchange(ref _handle, 0);
        if (value != 0) Owner.ReleaseChild(value);
    }
}

internal sealed class CppMetalBuffer(CppMetalDevice owner, ulong handle, in GpuBufferDescription description)
    : CppMetalResource(owner, handle, "buffer"), IGpuBuffer
{
    public uint SizeInBytes { get; } = description.SizeInBytes;
    internal bool IsUniform { get; } = (description.Usage & GpuBufferUsage.UniformBuffer) != 0;
    internal void RequireWindow(uint offset, uint length, string? side = null)
    {
        if (offset <= SizeInBytes && length <= SizeInBytes - offset) return;
        throw new GpuBufferTransferRangeException(GpuBufferTransferRefusal.WindowOutsideBuffer,
            "writeBytes", length, "The byte window exceeds the Metal buffer.")
        {
            Side = side,
            OffsetBytes = offset,
            SizeBytes = length,
            BufferBytes = SizeInBytes,
        };
    }
}

internal sealed unsafe class CppMetalFence(CppMetalDevice owner, ulong handle)
    : CppMetalResource(owner, handle, "fence"), IGpuFence
{
    public bool Signaled
    {
        get
        {
            ulong fence = HandleOrZero;
            if (Owner.FencePollTerminal || fence == 0) return true;
            khaoz_gpu_refusal refusal;
            uint signaled;
            int status = khaoz_gpu_fence_signaled(Owner.Identity, fence, &signaled, &refusal);
            if (Owner.FencePollTerminal) return true;
            // Native tokens can be revoked before Dispose publishes the terminal state.
            if (Owner.HandleOrZero == 0 && refusal.reason == (uint)KHAOZ_GPU_REASON_STALE) return false;
            Check(status, in refusal, nameof(Signaled), kind: "fence");
            return signaled != 0;
        }
    }

    public void Reset()
    {
        ulong device = Owner.HandleOrZero;
        ulong fence = HandleOrZero;
        if (device == 0 || fence == 0) return;
        khaoz_gpu_refusal refusal;
        int status = khaoz_gpu_fence_reset(device, fence, &refusal);
        if (Owner.HandleOrZero != 0)
            Check(status, in refusal, nameof(Reset), kind: "fence");
    }
}
