using System;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.khaoz_gpu_reason;
using static KhaozEngine.Native.Interop.khaoz_status_code;

namespace KhaozEngine.Gpu.Vulkan.Internal.Cpp;

internal static unsafe class CppGpuCall
{
    internal static VulkanFeatureException Unsupported(string feature, string? deviceName = null)
        => new(VulkanFeatureRefusal.CandidateFeatureUnavailable, $"The native Vulkan backend does not provide {feature}.")
        { FeatureName = feature, DeviceName = deviceName };

    internal static void Check(int status, in khaoz_gpu_refusal refusal, string operation, string? paramName = null,
        string kind = "buffer", GpuWindowKind? windowKind = null)
    {
        if (status == (int)KHAOZ_OK) return;
        string message = Message(operation);
        Exception? shaderFailure = NativeGpuShaderRefusal.Translate(in refusal, message, paramName);
        if (shaderFailure is not null) throw shaderFailure;
        Exception? recordingFailure = NativeGpuRecordingRefusal.Translate(in refusal, GpuBackendKind.VulkanNative, operation, message);
        if (recordingFailure is not null) throw recordingFailure;
        throw (khaoz_gpu_reason)refusal.reason switch
        {
            KHAOZ_GPU_REASON_OWNER => new GpuResourceOwnershipArgumentException(
                GpuResourceOwnershipRefusal.DifferentDevice, message, paramName)
            {
                ExpectedBackend = GpuBackendKind.VulkanNative,
                ResourceKind = ResourceKind(refusal.actual_kind),
                Context = operation,
                ResourceHandle = refusal.subject,
                ExpectedOwner = refusal.expected_owner,
                ActualOwner = refusal.actual_owner,
            },
            KHAOZ_GPU_REASON_STALE => Disposed(operation, ResourceKind(refusal.expected_kind), message),
            KHAOZ_GPU_REASON_RECORDING => Recording(GpuRecordingStateRefusal.BeginWhileRecording, operation, message),
            KHAOZ_GPU_REASON_NOT_RECORDING => Recording(
                operation == nameof(IGpuCommandList.End) ? GpuRecordingStateRefusal.EndWithoutRecording
                    : GpuRecordingStateRefusal.CommandOutsideRecording, operation, message),
            KHAOZ_GPU_REASON_ALREADY_SEALED => Recording(GpuRecordingStateRefusal.RecordingAlreadySealed, operation, message),
            KHAOZ_GPU_REASON_NOT_SEALED => Recording(GpuRecordingStateRefusal.SubmissionWithoutSeal, operation, message),
            KHAOZ_GPU_REASON_VALIDATION_REENTRY => Recording(GpuRecordingStateRefusal.ValidationSinkReentry, operation, message),
            KHAOZ_GPU_REASON_VALIDATION or KHAOZ_GPU_REASON_VALIDATION_LAYER_MISSING
                => new VulkanValidationException(VulkanValidationRefusal.MessengerUnavailable, message)
                {
                    Site = operation,
                    Diagnostic = message,
                    LayerMissing = refusal.reason == (uint)KHAOZ_GPU_REASON_VALIDATION_LAYER_MISSING,
                },
            KHAOZ_GPU_REASON_STAGING => new GpuStagingMapArgumentException(
                GpuStagingMapRefusal.StagingUsageRequired, message, paramName)
            {
                Backend = GpuBackendKind.VulkanNative,
                ResourceKind = kind,
                RequiredBufferUsage = kind == "buffer" ? GpuBufferUsage.Staging : null,
                RequiredTextureUsage = kind == "texture" ? GpuTextureUsage.Staging : null,
            },
            KHAOZ_GPU_REASON_ALREADY_MAPPED => new GpuStagingMapStateException(GpuStagingMapRefusal.AlreadyMapped, message)
            {
                Backend = GpuBackendKind.VulkanNative,
                ExistingMode = (GpuMapMode)refusal.existing_map_mode,
                RequestedMode = (GpuMapMode)refusal.requested_map_mode,
            },
            KHAOZ_GPU_REASON_USED_WHILE_MAPPED => new GpuStagingMapStateException(
                GpuStagingMapRefusal.UsedWhileMapped, message)
            {
                Backend = GpuBackendKind.VulkanNative,
                ExistingMode = (GpuMapMode)refusal.existing_map_mode,
                Command = operation,
            },
            KHAOZ_GPU_REASON_VERTEX_SPEC_CONSTANT_UNSUPPORTED => new VulkanFeatureException(
                VulkanFeatureRefusal.VertexInputSpecializationUnsupported, message)
            { FeatureName = "SPIR-V vertex input array specialization" },
            KHAOZ_GPU_REASON_DRIVER or KHAOZ_GPU_REASON_SHADER_MODULE or KHAOZ_GPU_REASON_DESCRIPTOR_LAYOUT
                or KHAOZ_GPU_REASON_DESCRIPTOR_POOL or KHAOZ_GPU_REASON_DESCRIPTOR_ALLOCATE
                or KHAOZ_GPU_REASON_PIPELINE_LAYOUT or KHAOZ_GPU_REASON_GRAPHICS_PIPELINE
                => NativeFailure(in refusal, message),
            KHAOZ_GPU_REASON_DEVICE_STATE => DeviceState(operation, message),
            KHAOZ_GPU_REASON_WINDOW_CLOSE_INCONCLUSIVE => ClosePending(in refusal, message),
            KHAOZ_GPU_REASON_WINDOW_FRAME_UNAVAILABLE or KHAOZ_GPU_REASON_WINDOW_FRAME_STALE
                or KHAOZ_GPU_REASON_WINDOW_FRAMEBUFFER_OWNED or KHAOZ_GPU_REASON_WINDOW_QUEUE_BUSY
                or KHAOZ_GPU_REASON_WINDOW_THREAD => CppGpuPresentationRefusal.Translate(in refusal, operation, message, windowKind),
            KHAOZ_GPU_REASON_SAMPLER_ADDRESS =>
                new ArgumentOutOfRangeException("value", (GpuSamplerAddress)refusal.invalid_value, message),
            KHAOZ_GPU_REASON_SAMPLER_FILTER =>
                new ArgumentOutOfRangeException("value", (GpuSamplerFilter)refusal.invalid_value, message),
            KHAOZ_GPU_REASON_NOT_MAPPED => MapState(GpuStagingMapRefusal.NotMapped, operation, message),
            KHAOZ_GPU_REASON_UNSUPPORTED => Unsupported(operation),
            KHAOZ_GPU_REASON_FENCE_BUSY => new VulkanResultException(VulkanResultRefusal.CompletionFenceArmed, message)
            { Call = operation, FenceHandle = refusal.subject },
            KHAOZ_GPU_REASON_DEVICE_LOST => new VulkanResultException(VulkanResultRefusal.CandidateDeviceLost, message)
            {
                Call = Marshal.PtrToStringUTF8((nint)refusal.driver_call) ?? operation,
                ResultCode = refusal.driver_result,
                ResultToken = VulkanResultCodes.Token(refusal.driver_result),
            },
            _ => (khaoz_status_code)status switch
            {
                KHAOZ_ERROR_INVALID_ARGUMENT or KHAOZ_ERROR_WRONG_KIND => new ArgumentException(message, paramName),
                KHAOZ_ERROR_OUT_OF_MEMORY => new OutOfMemoryException(message),
                _ => DeviceState(operation, message),
            },
        };
    }

    internal static void CheckDestroy(int status, in khaoz_gpu_refusal refusal, GpuWindowKind? windowKind,
        out GpuDeviceCloseState? closeState)
    {
        closeState = null;
        try { Check(status, in refusal, nameof(IDisposable.Dispose), windowKind: windowKind); }
        catch (Exception error) when (error is not IGpuCloseOutcome { CloseRefusal: not null }
            && refusal.reason != (uint)KHAOZ_GPU_REASON_STALE)
        {
            var reason = (khaoz_gpu_reason)refusal.reason is KHAOZ_GPU_REASON_DEVICE_STATE or KHAOZ_GPU_REASON_VALIDATION_REENTRY
                ? GpuCloseRefusal.DeviceBusy : GpuCloseRefusal.WorkPending;
            closeState = new(reason, true, windowKind);
            throw;
        }
    }

    static VulkanResultException ClosePending(in khaoz_gpu_refusal refusal, string message)
    {
        string? call = Marshal.PtrToStringUTF8((nint)refusal.driver_call);
        return new(VulkanResultRefusal.PresentationCloseInconclusive, message)
        {
            Call = call,
            ResultCode = refusal.driver_result != 0 ? refusal.driver_result : null,
            ResultToken = refusal.driver_result != 0 ? VulkanResultCodes.Token(refusal.driver_result) : null,
            DeviceHandle = refusal.subject,
            WindowKind = CppGpuPresentationRefusal.WindowKind(refusal.actual_kind),
            CloseRefusal = call is "window_call" or "submission_admission" ? GpuCloseRefusal.DeviceBusy : GpuCloseRefusal.WorkPending,
        };
    }

    internal static void CheckTimestamp(int status, in khaoz_gpu_refusal refusal, string operation, string parameter)
    {
        if (status == (int)KHAOZ_OK) return;
        var failure = NativeGpuTimestampRefusal.Translate(in refusal, GpuBackendKind.VulkanNative,
            operation, Message(operation), parameter);
        if (failure is not null) throw failure;
        Check(status, in refusal, operation, parameter);
    }

    internal static VulkanResultException NativeFailure(in khaoz_gpu_refusal refusal, string message)
        => new(VulkanResultRefusal.NativeCallFailed, message)
        {
            Call = Marshal.PtrToStringUTF8((nint)refusal.driver_call),
            ResultCode = refusal.driver_result,
            ResultToken = VulkanResultCodes.Token(refusal.driver_result),
        };

    static VulkanResultException DeviceState(string operation, string message)
        => new(VulkanResultRefusal.CandidateDeviceFaulted, message) { Call = operation };

    internal static string Message(string operation) => NativeGpuApi.Message(operation);

    internal static GpuResourceOwnershipDisposedException Disposed(string operation, string kind, string message)
        => new(GpuResourceOwnershipRefusal.NativeHandleReleased, kind, message)
        { NativeHandleKind = kind, ResourceKind = kind, Context = operation };

    static GpuRecordingStateException Recording(GpuRecordingStateRefusal reason, string operation, string message)
        => new(reason, message) { Backend = GpuBackendKind.VulkanNative, Command = operation };

    static GpuStagingMapStateException MapState(GpuStagingMapRefusal reason, string operation, string message)
        => new(reason, message) { Backend = GpuBackendKind.VulkanNative, Command = operation };

    static string ResourceKind(uint kind) => (khaoz_gpu_kind)kind switch
    {
        khaoz_gpu_kind.KHAOZ_GPU_KIND_DEVICE => "device",
        khaoz_gpu_kind.KHAOZ_GPU_KIND_BUFFER => "buffer",
        khaoz_gpu_kind.KHAOZ_GPU_KIND_COMMANDS => "command list",
        khaoz_gpu_kind.KHAOZ_GPU_KIND_FENCE => "fence",
        khaoz_gpu_kind.KHAOZ_GPU_KIND_TIMESTAMP_POOL => "timestamp pool",
        khaoz_gpu_kind.KHAOZ_GPU_KIND_TEXTURE => "texture",
        khaoz_gpu_kind.KHAOZ_GPU_KIND_SAMPLER => "sampler",
        khaoz_gpu_kind.KHAOZ_GPU_KIND_SHADER_PROGRAM => "shader program",
        khaoz_gpu_kind.KHAOZ_GPU_KIND_COMPUTE_PROGRAM => "compute program",
        khaoz_gpu_kind.KHAOZ_GPU_KIND_COMPUTE_PIPELINE => "compute pipeline",
        khaoz_gpu_kind.KHAOZ_GPU_KIND_RESOURCE_LAYOUT => "resource layout",
        khaoz_gpu_kind.KHAOZ_GPU_KIND_RESOURCE_SET => "resource set",
        khaoz_gpu_kind.KHAOZ_GPU_KIND_GRAPHICS_PIPELINE => "graphics pipeline",
        khaoz_gpu_kind.KHAOZ_GPU_KIND_FRAMEBUFFER => "framebuffer",
        _ => "resource",
    };
}
