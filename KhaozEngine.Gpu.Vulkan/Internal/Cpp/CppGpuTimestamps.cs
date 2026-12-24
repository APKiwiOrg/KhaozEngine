using System;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Gpu.Vulkan.Internal.Cpp.CppGpuCall;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_gpu_timestamp_operation;

namespace KhaozEngine.Gpu.Vulkan.Internal.Cpp;

internal sealed unsafe partial class CppGpuFactory
{
    public IGpuTimestampPool CreateTimestampPool(uint capacity)
    {
        const string operation = nameof(CreateTimestampPool);
        if (capacity == 0 && !device.Capabilities.SupportsTimestamps)
            throw NativeGpuTimestampRefusal.Unsupported(GpuBackendKind.VulkanNative, operation, "Vulkan timestamps are unavailable.");
        var request = new khaoz_gpu_timestamp_pool_desc
        {
            size = (uint)sizeof(khaoz_gpu_timestamp_pool_desc),
            version = KHAOZ_GPU_DESCRIPTOR_VERSION,
            capacity = capacity,
        };
        ulong pool;
        khaoz_gpu_refusal refusal;
        int status = khaoz_gpu_timestamp_pool_create(device.Handle, &request, &pool, &refusal);
        device.NoteLoss(in refusal);
        CheckTimestamp(status, in refusal, operation, nameof(capacity));
        return new CppGpuTimestampPool(device, pool, capacity);
    }
}

internal sealed unsafe partial class CppGpuCommands : IGpuCommandListTimestampEnd
{
    public void BeginTimestamps(IGpuTimestampPool pool, uint count)
        => MarkTimestamp(pool, KHAOZ_GPU_TIMESTAMP_BEGIN, count, nameof(BeginTimestamps), nameof(count));

    public void WriteTimestamp(IGpuTimestampPool pool, uint index)
        => MarkTimestamp(pool, KHAOZ_GPU_TIMESTAMP_WRITE, index, nameof(WriteTimestamp), nameof(index));

    public void EndTimestamps(IGpuTimestampPool pool)
        => MarkTimestamp(pool, KHAOZ_GPU_TIMESTAMP_END, 0, nameof(EndTimestamps), nameof(pool));

    public void FinishTimestampsOnEnd(IGpuTimestampPool pool, uint finalIndex)
        => MarkTimestamp(pool, KHAOZ_GPU_TIMESTAMP_ARM_FINAL, finalIndex, nameof(FinishTimestampsOnEnd), nameof(finalIndex));

    void MarkTimestamp(IGpuTimestampPool pool, khaoz_gpu_timestamp_operation marker, uint value, string operation,
        string parameter)
    {
        ulong owner = Owner.Handle;
        ulong commands = Handle;
        khaoz_gpu_refusal refusal;
        var candidatePool = pool as CppGpuTimestampPool;
        bool foreign = candidatePool is not null && !candidatePool.BelongsTo(Owner);
        bool supported = Owner.Capabilities.SupportsTimestamps;
        if (!supported || foreign)
        {
            Check(khaoz_gpu_commands_require_recording(owner, commands, &refusal), in refusal, operation);
            if (!supported)
                throw NativeGpuTimestampRefusal.Unsupported(GpuBackendKind.VulkanNative, operation, "Vulkan timestamps are unavailable.");
            throw candidatePool!.ForeignOwner(owner, operation);
        }

        var native = Require<CppGpuTimestampPool>(pool, nameof(pool), operation, "timestamp pool");
        var request = new khaoz_gpu_timestamp_command_desc
        {
            size = (uint)sizeof(khaoz_gpu_timestamp_command_desc),
            version = KHAOZ_GPU_DESCRIPTOR_VERSION,
            pool = native.Handle,
            operation = (uint)marker,
            value = value,
        };
        int status = khaoz_gpu_commands_timestamps(owner, commands, &request, &refusal);
        if (refusal.reason == (uint)khaoz_gpu_reason.KHAOZ_GPU_REASON_OWNER)
            throw native.ForeignOwner(refusal.expected_owner, operation, refusal.actual_owner, refusal.subject);
        Owner.NoteLoss(in refusal);
        CheckTimestamp(status, in refusal, operation, parameter);
    }
}

internal sealed unsafe class CppGpuTimestampPool(CppGpuDevice owner, ulong handle, uint capacity)
    : CppGpuResource(owner, handle, "timestamp pool"), IGpuTimestampPool
{
    public uint Capacity { get; } = capacity;

    internal bool BelongsTo(CppGpuDevice expected) => ReferenceEquals(Owner, expected);

    internal GpuResourceOwnershipArgumentException ForeignOwner(ulong expectedOwner, string operation,
        ulong? actualOwner = null, ulong? resourceHandle = null)
        => new(GpuResourceOwnershipRefusal.DifferentDevice, "The timestamp pool belongs to another Vulkan device.", "pool")
        {
            ExpectedBackend = GpuBackendKind.VulkanNative,
            ResourceKind = "timestamp pool",
            ResourceHandle = resourceHandle ?? Handle,
            ExpectedOwner = expectedOwner,
            ActualOwner = actualOwner ?? Owner.Handle,
            ActualType = GetType(),
            ExpectedType = typeof(CppGpuTimestampPool),
            Context = operation,
        };

    public GpuTimestampStatus TryResolve(IGpuFence completion, Span<ulong> ticks, out double tickPeriodNanoseconds)
    {
        const string operation = nameof(TryResolve);
        var fence = Require<CppGpuFence>(completion, nameof(completion), operation, "fence");
        var result = new khaoz_gpu_timestamp_resolve_result
        {
            size = (uint)sizeof(khaoz_gpu_timestamp_resolve_result),
            version = KHAOZ_GPU_DESCRIPTOR_VERSION,
        };
        fixed (ulong* destination = ticks)
        {
            var request = new khaoz_gpu_timestamp_resolve_desc
            {
                size = (uint)sizeof(khaoz_gpu_timestamp_resolve_desc),
                version = KHAOZ_GPU_DESCRIPTOR_VERSION,
                fence = fence.Handle,
                ticks = destination,
                tick_capacity = (uint)ticks.Length,
            };
            khaoz_gpu_refusal refusal;
            int status = khaoz_gpu_timestamp_try_resolve(Owner.Handle, Handle, &request, &result, &refusal);
            Owner.NoteLoss(in refusal);
            CheckTimestamp(status, in refusal, operation, refusal.reason == (uint)khaoz_gpu_reason.KHAOZ_GPU_REASON_TIMESTAMP_OUTPUT
                ? nameof(ticks) : nameof(completion));
        }
        tickPeriodNanoseconds = BitConverter.UInt64BitsToDouble(result.period_bits);
        return (GpuTimestampStatus)result.status;
    }
}
