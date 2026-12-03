using System;
using KhaozEngine.Gpu;
using static KhaozEngine.Native.Interop.khaoz_gpu_reason;

namespace KhaozEngine.Native.Interop;

internal static class NativeGpuRecordingRefusal
{
    internal static Exception? Translate(in khaoz_gpu_refusal refusal, GpuBackendKind backend, string command, string message)
        => (khaoz_gpu_reason)refusal.reason switch
        {
            KHAOZ_GPU_REASON_RECORDING => State(GpuRecordingStateRefusal.BeginWhileRecording, backend, command, message),
            KHAOZ_GPU_REASON_NOT_RECORDING => State(command == nameof(IGpuCommandList.End)
                ? GpuRecordingStateRefusal.EndWithoutRecording : GpuRecordingStateRefusal.CommandOutsideRecording,
                backend, command, message),
            KHAOZ_GPU_REASON_ALREADY_SEALED => State(GpuRecordingStateRefusal.RecordingAlreadySealed, backend, command, message),
            KHAOZ_GPU_REASON_NOT_SEALED => State(GpuRecordingStateRefusal.SubmissionWithoutSeal, backend, command, message),
            KHAOZ_GPU_REASON_VALIDATION_REENTRY => State(GpuRecordingStateRefusal.ValidationSinkReentry, backend, command, message),
            KHAOZ_GPU_REASON_COMPUTE_PIPELINE_NOT_BOUND => new GpuRecordingStateException(
                GpuRecordingStateRefusal.ComputePipelineNotBound, message) { Backend = backend, Command = command },
            KHAOZ_GPU_REASON_DRAW_SET_MISSING => BoundSet(GpuRecordingStateRefusal.ResourceSetNotBound,
                backend, command, message, refusal.binding),
            KHAOZ_GPU_REASON_DRAW_SET_INCOMPATIBLE => BoundSet(GpuRecordingStateRefusal.ResourceSetIncompatible,
                backend, command, message, refusal.binding),
            KHAOZ_GPU_REASON_DRAW_SET_SLOT => new ArgumentOutOfRangeException("slot", refusal.invalid_value, message),
            KHAOZ_GPU_REASON_DRAW_DYNAMIC_ELEMENT => new GpuDynamicBindingException(
                GpuDynamicBindingRefusal.DynamicElementMissing, message, "dynamicOffset")
                { Backend = backend, Set = refusal.binding, DynamicOffset = refusal.invalid_value },
            KHAOZ_GPU_REASON_DRAW_DYNAMIC_ALIGNMENT => Misaligned(in refusal, backend, message),
            KHAOZ_GPU_REASON_DRAW_DYNAMIC_RANGE => OutsideWindow(in refusal, backend, message),
            KHAOZ_GPU_REASON_DISPATCH_GROUP_COUNT => GpuDispatchLimits.CreateRefusal(
                refusal.binding, refusal.invalid_value, message),
            _ => null,
        };

    static GpuRecordingStateException State(GpuRecordingStateRefusal reason, GpuBackendKind backend,
        string command, string message) => new(reason, message) { Backend = backend, Command = command };

    static GpuRecordingStateException BoundSet(GpuRecordingStateRefusal reason, GpuBackendKind backend,
        string command, string message, uint slot)
        => new(reason, message) { Backend = backend, Command = command, Slot = slot };

    static GpuDynamicBindingRangeException Misaligned(in khaoz_gpu_refusal refusal, GpuBackendKind backend, string message)
    {
        var offset = refusal.dynamic_offset;
        bool metal = backend == GpuBackendKind.MetalNative;
        ulong composed = offset.ring_base + offset.range_offset + offset.caller_offset;
        return new(GpuDynamicBindingRefusal.OffsetMisaligned, metal ? "dynamicOffset" : "dynamicUniform",
            metal ? (object)offset.caller_offset : composed, message)
        {
            Set = metal ? null : refusal.binding,
            Binding = metal ? null : refusal.shader_stage,
            ComposedOffset = composed,
            AlignmentBytes = refusal.limit,
            RingBase = offset.ring_base,
            RangeOffset = offset.range_offset,
            DynamicOffset = offset.caller_offset,
            RangeBytes = offset.range_bytes,
            SegmentStride = metal && offset.segment_stride == 0 ? null : offset.segment_stride,
        };
    }

    static GpuDynamicBindingRangeException OutsideWindow(in khaoz_gpu_refusal refusal, GpuBackendKind backend, string message)
    {
        var offset = refusal.dynamic_offset;
        bool metal = backend == GpuBackendKind.MetalNative;
        return new(GpuDynamicBindingRefusal.WindowOutsideSegment, "range",
            metal ? (object)offset.range_bytes : (ulong)offset.range_bytes, message)
        {
            RangeOffset = offset.range_offset,
            DynamicOffset = offset.caller_offset,
            RangeBytes = offset.range_bytes,
            SegmentStride = offset.segment_stride,
            RecoveryOperation = metal ? "GpuBufferRange" : null,
        };
    }
}
