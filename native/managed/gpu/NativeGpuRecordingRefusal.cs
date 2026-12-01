using System;
using KhaozEngine.Gpu;
using static KhaozEngine.Native.Interop.khaoz_gpu_reason;

namespace KhaozEngine.Native.Interop;

internal static class NativeGpuRecordingRefusal
{
    internal static Exception? Translate(in khaoz_gpu_refusal refusal, GpuBackendKind backend, string command, string message)
        => (khaoz_gpu_reason)refusal.reason switch
        {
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
            KHAOZ_GPU_REASON_DRAW_DYNAMIC_ALIGNMENT => Misaligned(in refusal, message),
            KHAOZ_GPU_REASON_DRAW_DYNAMIC_RANGE => new GpuDynamicBindingRangeException(
                GpuDynamicBindingRefusal.WindowOutsideSegment, "range", refusal.actual_owner, message)
                {
                    RangeOffset = refusal.expected_owner,
                    DynamicOffset = refusal.invalid_value,
                    RangeBytes = refusal.actual_owner,
                    SegmentStride = refusal.subject,
                },
            KHAOZ_GPU_REASON_DISPATCH_GROUP_COUNT => new ArgumentOutOfRangeException(
                GroupCountParameter(refusal.binding), refusal.invalid_value, message),
            _ => null,
        };

    static GpuRecordingStateException BoundSet(GpuRecordingStateRefusal reason, GpuBackendKind backend,
        string command, string message, uint slot)
        => new(reason, message) { Backend = backend, Command = command, Slot = slot };

    static GpuDynamicBindingRangeException Misaligned(in khaoz_gpu_refusal refusal, string message)
    {
        ulong composed = refusal.expected_owner + refusal.invalid_value;
        return new(GpuDynamicBindingRefusal.OffsetMisaligned, "dynamicUniform", composed, message)
        {
            Set = refusal.binding,
            Binding = refusal.shader_stage,
            ComposedOffset = composed,
            AlignmentBytes = refusal.limit,
            RingBase = 0,
            RangeOffset = refusal.expected_owner,
            DynamicOffset = refusal.invalid_value,
            RangeBytes = refusal.actual_owner,
            SegmentStride = refusal.subject,
        };
    }

    static string? GroupCountParameter(uint axis) => axis switch
    {
        0 => "groupCountX",
        1 => "groupCountY",
        2 => "groupCountZ",
        _ => null,
    };
}
