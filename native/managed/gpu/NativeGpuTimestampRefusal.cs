using System;
using KhaozEngine.Gpu;
using static KhaozEngine.Native.Interop.khaoz_gpu_reason;

namespace KhaozEngine.Native.Interop;

internal static class NativeGpuTimestampRefusal
{
    internal static GpuTimestampUnsupportedException Unsupported(GpuBackendKind backend, string command, string message)
        => new(GpuTimestampRefusal.TimestampUnsupported, message) { Backend = backend, Command = command };

    internal static Exception? Translate(in khaoz_gpu_refusal refusal, GpuBackendKind backend, string command,
        string message, string? parameter) => (khaoz_gpu_reason)refusal.reason switch
    {
        KHAOZ_GPU_REASON_TIMESTAMP_UNAVAILABLE => Unsupported(backend, command, message),
        KHAOZ_GPU_REASON_DEVICE_LOST => new GpuTimestampStateException(
            GpuTimestampRefusal.TimestampDeviceUnavailable, message) { Backend = backend },
        KHAOZ_GPU_REASON_TIMESTAMP_UNRESOLVED => new GpuTimestampStateException(GpuTimestampRefusal.UnresolvedBatch, message)
            { Count = refusal.required_usage, Backend = backend },
        KHAOZ_GPU_REASON_TIMESTAMP_NOT_RECORDING => new GpuTimestampStateException(GpuTimestampRefusal.BatchNotRecording, message)
            { Command = command },
        KHAOZ_GPU_REASON_TIMESTAMP_WRONG_RECORDING => new GpuTimestampStateException(GpuTimestampRefusal.WrongRecording, message)
            { Backend = backend, Command = command, RecordingId = refusal.limit },
        KHAOZ_GPU_REASON_TIMESTAMP_FINAL_INDEX => new GpuTimestampRangeException(GpuTimestampRefusal.FinalIndexRequired,
            parameter, refusal.invalid_value, message) { FinalIndex = refusal.binding, Count = refusal.required_usage },
        KHAOZ_GPU_REASON_TIMESTAMP_SEQUENCE => new GpuTimestampStateException(GpuTimestampRefusal.IndexOutOfSequence, message)
            { Index = refusal.invalid_value, ExpectedIndex = refusal.binding, Count = refusal.required_usage },
        KHAOZ_GPU_REASON_TIMESTAMP_INCOMPLETE => new GpuTimestampStateException(GpuTimestampRefusal.IncompleteBatch, message)
            { WrittenCount = refusal.binding, Count = refusal.required_usage },
        KHAOZ_GPU_REASON_TIMESTAMP_TAIL_ARMED => new GpuTimestampStateException(GpuTimestampRefusal.TailAlreadyArmed, message)
            { Backend = backend },
        KHAOZ_GPU_REASON_TIMESTAMP_TAIL_PREFIX => new GpuTimestampStateException(GpuTimestampRefusal.TailPrefixIncomplete, message)
            { ExpectedIndex = refusal.binding, FinalIndex = refusal.invalid_value, Count = refusal.required_usage },
        KHAOZ_GPU_REASON_TIMESTAMP_MANUAL_ARMED =>
            new GpuTimestampStateException(GpuTimestampRefusal.ManualFinalizationWhileArmed, message)
            { Backend = backend, Command = command },
        KHAOZ_GPU_REASON_TIMESTAMP_NOT_ENDED => new GpuTimestampStateException(GpuTimestampRefusal.BatchNotEnded, message)
            { Command = command, Count = refusal.required_usage },
        KHAOZ_GPU_REASON_TIMESTAMP_OUTPUT => new GpuTimestampArgumentException(GpuTimestampRefusal.OutputTooSmall, message, parameter)
            { SuppliedCount = (int)refusal.invalid_value, RequiredCount = (uint)refusal.limit },
        KHAOZ_GPU_REASON_RANGE => new ArgumentOutOfRangeException(parameter, refusal.invalid_value, message),
        _ => null,
    };
}
