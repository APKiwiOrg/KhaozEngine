using System;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Gpu.Metal.Internal.Cpp.CppMetalCall;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_gpu_reason;
using static KhaozEngine.Native.Interop.khaoz_gpu_timestamp_operation;

namespace KhaozEngine.Gpu.Metal.Internal.Cpp;

internal unsafe partial class CppMetalDevice
{
    internal IGpuTimestampPool CreateTimestampPool(uint capacity)
    {
        const string command = nameof(CreateTimestampPool);
        ulong owner = RequireHandle();
        if (capacity == 0) throw new ArgumentOutOfRangeException(nameof(capacity));
        if (!Capabilities.SupportsTimestamps)
            throw NativeGpuTimestampRefusal.Unsupported(Backend, command, "This Metal device has no usable timestamp counters.");
        _ = checked(capacity * sizeof(ulong));
        var request = new khaoz_gpu_timestamp_pool_desc
        {
            size = (uint)sizeof(khaoz_gpu_timestamp_pool_desc),
            version = KHAOZ_GPU_DESCRIPTOR_VERSION,
            capacity = capacity,
        };
        khaoz_gpu_refusal refusal;
        ulong pool;
        int status = khaoz_gpu_timestamp_pool_create(owner, &request, &pool, &refusal);
        NoteLoss(in refusal);
        CppMetalTimestampPool.CheckTimestamp(status, in refusal, command, nameof(capacity));
        return new CppMetalTimestampPool(this, pool, capacity);
    }
}

internal sealed unsafe partial class CppMetalCommands
{
    public void BeginTimestamps(IGpuTimestampPool pool, uint count)
        => MarkTimestamp(pool, KHAOZ_GPU_TIMESTAMP_BEGIN, count, nameof(BeginTimestamps), nameof(count));

    public void WriteTimestamp(IGpuTimestampPool pool, uint index)
        => MarkTimestamp(pool, KHAOZ_GPU_TIMESTAMP_WRITE, index, nameof(WriteTimestamp), nameof(index));

    public void EndTimestamps(IGpuTimestampPool pool)
        => MarkTimestamp(pool, KHAOZ_GPU_TIMESTAMP_END, 0, nameof(EndTimestamps), nameof(pool));

    public void FinishTimestampsOnEnd(IGpuTimestampPool pool, uint finalIndex)
        => MarkTimestamp(pool, KHAOZ_GPU_TIMESTAMP_ARM_FINAL, finalIndex, nameof(FinishTimestampsOnEnd), nameof(finalIndex));

    void MarkTimestamp(IGpuTimestampPool pool, khaoz_gpu_timestamp_operation marker, uint value, string command,
        string parameter)
    {
        ulong list = RequireHandle(command);
        ulong owner = Owner.RequireHandle();
        khaoz_gpu_refusal refusal;
        CppMetalTimestampPool.CheckTimestamp(khaoz_gpu_commands_require_recording(owner, list, &refusal),
            in refusal, command, nameof(pool));
        ArgumentNullException.ThrowIfNull(pool);
        if (!Owner.Capabilities.SupportsTimestamps)
            throw NativeGpuTimestampRefusal.Unsupported(Owner.Backend, command, "This Metal device has no usable timestamp counters.");
        if (pool is not CppMetalTimestampPool native)
            throw CppMetalTimestampPool.ForeignResource(pool, typeof(CppMetalTimestampPool), nameof(pool), "timestamp pool", "timestamp pool");
        ulong token = native.RequirePool(Owner, command);
        var request = new khaoz_gpu_timestamp_command_desc
        {
            size = (uint)sizeof(khaoz_gpu_timestamp_command_desc),
            version = KHAOZ_GPU_DESCRIPTOR_VERSION,
            pool = token,
            operation = (uint)marker,
            value = value,
        };
        int status = khaoz_gpu_commands_timestamps(owner, list, &request, &refusal);
        if (refusal.reason == (uint)KHAOZ_GPU_REASON_TIMESTAMP_NOT_RECORDING)
            throw new GpuTimestampStateException(GpuTimestampRefusal.WrongRecording, NativeGpuApi.Message(command))
            { Backend = Owner.Backend, Command = command };
        Owner.NoteLoss(in refusal);
        CppMetalTimestampPool.CheckTimestamp(status, in refusal, command, parameter);
    }
}

internal sealed unsafe class CppMetalTimestampPool(CppMetalDevice owner, ulong handle, uint capacity)
    : CppMetalResource(owner, handle, "timestamp pool"), IGpuTimestampPool
{
    public uint Capacity { get; } = capacity;

    internal ulong RequirePool(CppMetalDevice device, string command)
    {
        ObjectDisposedException.ThrowIf(HandleOrZero == 0, this);
        if (Owner.HandleOrZero == 0) throw DeviceUnavailable();
        return RequireOwner(device, command, "pool", context: "timestamp pool");
    }

    public GpuTimestampStatus TryResolve(IGpuFence completion, Span<ulong> ticks, out double tickPeriodNanoseconds)
    {
        const string command = nameof(TryResolve);
        tickPeriodNanoseconds = 0d;
        ObjectDisposedException.ThrowIf(HandleOrZero == 0, this);
        ulong owner = Owner.HandleOrZero;
        if (owner == 0) throw DeviceUnavailable();
        ArgumentNullException.ThrowIfNull(completion);
        if (completion is not CppMetalFence fence)
            throw ForeignResource(completion, typeof(CppMetalFence), nameof(completion), "completion fence", "timestamp completion");
        ulong fenceToken = fence.RequireOwner(Owner, command, nameof(completion), context: "completion");
        var result = new khaoz_gpu_timestamp_resolve_result
        {
            size = (uint)sizeof(khaoz_gpu_timestamp_resolve_result),
            version = KHAOZ_GPU_DESCRIPTOR_VERSION,
        };
        fixed (ulong* output = ticks)
        {
            var request = new khaoz_gpu_timestamp_resolve_desc
            {
                size = (uint)sizeof(khaoz_gpu_timestamp_resolve_desc),
                version = KHAOZ_GPU_DESCRIPTOR_VERSION,
                fence = fenceToken,
                ticks = output,
                tick_capacity = (uint)ticks.Length,
            };
            khaoz_gpu_refusal refusal;
            int status = khaoz_gpu_timestamp_try_resolve(owner, HandleOrZero, &request, &result, &refusal);
            if (status != 0 && Owner.HandleOrZero == 0) throw DeviceUnavailable();
            Owner.NoteLoss(in refusal);
            CheckTimestamp(status, in refusal, command, nameof(ticks));
        }
        tickPeriodNanoseconds = BitConverter.UInt64BitsToDouble(result.period_bits);
        return (GpuTimestampStatus)result.status;
    }

    internal static void CheckTimestamp(int status, in khaoz_gpu_refusal refusal, string command, string parameter)
    {
        if (status == 0) return;
        string message = NativeGpuApi.Message(command);
        switch ((khaoz_gpu_reason)refusal.reason)
        {
            case KHAOZ_GPU_REASON_TIMESTAMP_FINAL_INDEX:
                throw new GpuTimestampRangeException(GpuTimestampRefusal.FinalIndexRequired, parameter, null, message)
                { FinalIndex = refusal.binding, Count = refusal.required_usage };
            case KHAOZ_GPU_REASON_TIMESTAMP_NOT_ENDED:
                throw new GpuTimestampStateException(GpuTimestampRefusal.BatchNotEnded, message)
                { Backend = GpuBackendKind.MetalNative, Command = command, Count = refusal.required_usage };
            case KHAOZ_GPU_REASON_TIMESTAMP_OUTPUT:
                throw new GpuTimestampArgumentException(GpuTimestampRefusal.OutputTooSmall, message, parameter)
                { Backend = GpuBackendKind.MetalNative, SuppliedCount = (int)refusal.invalid_value, RequiredCount = (uint)refusal.limit };
        }
        if (NativeGpuTimestampRefusal.Translate(in refusal, GpuBackendKind.MetalNative, command, message, parameter) is { } error)
            throw error;
        CppMetalCall.Check(status, in refusal, command, parameter, "timestamp pool");
    }

    internal static GpuResourceOwnershipArgumentException ForeignResource(object resource, Type expected,
        string parameter, string kind, string context)
        => new(GpuResourceOwnershipRefusal.ForeignBackend, "Use a resource from this Metal device.", parameter)
        { ExpectedBackend = GpuBackendKind.MetalNative, ActualType = resource.GetType(), ExpectedType = expected, ResourceKind = kind, Context = context };

    static GpuTimestampStateException DeviceUnavailable()
        => new(GpuTimestampRefusal.TimestampDeviceUnavailable, "The native Metal timestamp device is disposed or lost.")
        { Backend = GpuBackendKind.MetalNative };
}
