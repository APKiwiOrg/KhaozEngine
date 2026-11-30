using System;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.khaoz_gpu_reason;
using static KhaozEngine.Native.Interop.khaoz_status_code;

namespace KhaozEngine.Gpu.Vulkan.Internal.Cpp;

internal static unsafe class CppGpuCall
{
    internal static VulkanFeatureException Unsupported(string feature)
        => new(VulkanFeatureRefusal.CandidateFeatureUnavailable, $"The native Vulkan candidate does not provide {feature}.")
        { FeatureName = feature };

    internal static void Check(int status, in khaoz_gpu_refusal refusal, string operation, string? paramName = null,
        string kind = "buffer")
    {
        if (status == (int)KHAOZ_OK) return;
        string message = Message(operation);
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
            KHAOZ_GPU_REASON_VALIDATION => new VulkanValidationException(VulkanValidationRefusal.MessengerUnavailable, message)
            { Site = operation, Diagnostic = message },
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
            KHAOZ_GPU_REASON_FLOAT_CONTROLS => new GpuShaderPolicyUnsupportedException(
                GpuShaderPolicyRefusal.FloatControlsUnavailable, (GpuShaderStages)refusal.shader_stage),
            KHAOZ_GPU_REASON_SPIRV_LENGTH => SpirvValidation.InvalidLength((int)refusal.invalid_value),
            KHAOZ_GPU_REASON_VERTEX_SPEC_CONSTANT_UNSUPPORTED => new VulkanFeatureException(
                VulkanFeatureRefusal.VertexInputSpecializationUnsupported, message)
            { FeatureName = "SPIR-V vertex input array specialization" },
            KHAOZ_GPU_REASON_SHADER_MODULE => NativeFailure("vkCreateShaderModule", refusal.driver_result, message),
            KHAOZ_GPU_REASON_DESCRIPTOR_LAYOUT => NativeFailure("vkCreateDescriptorSetLayout", refusal.driver_result, message),
            KHAOZ_GPU_REASON_DESCRIPTOR_POOL => NativeFailure("vkCreateDescriptorPool", refusal.driver_result, message),
            KHAOZ_GPU_REASON_DESCRIPTOR_ALLOCATE => NativeFailure("vkAllocateDescriptorSets", refusal.driver_result, message),
            KHAOZ_GPU_REASON_PIPELINE_LAYOUT => NativeFailure("vkCreatePipelineLayout", refusal.driver_result, message),
            KHAOZ_GPU_REASON_GRAPHICS_PIPELINE => NativeFailure("vkCreateGraphicsPipelines", refusal.driver_result, message),
            KHAOZ_GPU_REASON_SAMPLER_ADDRESS =>
                new ArgumentOutOfRangeException("value", (GpuSamplerAddress)refusal.invalid_value, message),
            KHAOZ_GPU_REASON_SAMPLER_FILTER =>
                new ArgumentOutOfRangeException("value", (GpuSamplerFilter)refusal.invalid_value, message),
            KHAOZ_GPU_REASON_NOT_MAPPED => MapState(GpuStagingMapRefusal.NotMapped, operation, message),
            KHAOZ_GPU_REASON_UNSUPPORTED => Unsupported(operation),
            KHAOZ_GPU_REASON_FENCE_BUSY => new VulkanResultException(VulkanResultRefusal.CompletionFenceArmed, message)
            { Call = operation, FenceHandle = refusal.subject },
            KHAOZ_GPU_REASON_DEVICE_LOST => new VulkanResultException(VulkanResultRefusal.CandidateDeviceLost, message)
            { Call = operation, ResultCode = refusal.driver_result },
            _ => (khaoz_status_code)status switch
            {
                KHAOZ_ERROR_INVALID_ARGUMENT or KHAOZ_ERROR_WRONG_KIND => new ArgumentException(message, paramName),
                KHAOZ_ERROR_OUT_OF_MEMORY => new OutOfMemoryException(message),
                _ => new VulkanResultException(VulkanResultRefusal.NativeCallFailed, message)
                { Call = operation, ResultCode = refusal.driver_result, ResultToken = ((khaoz_gpu_reason)refusal.reason).ToString() },
            },
        };
    }

    static VulkanResultException NativeFailure(string call, int result, string message)
        => new(VulkanResultRefusal.NativeCallFailed, message)
        {
            Call = call,
            ResultCode = result,
            ResultToken = VulkanResultCodes.Token(result),
        };

    internal static string Message(string operation)
    {
        const int capacity = 2048;
        sbyte* data = stackalloc sbyte[capacity];
        KhaozNative.khaoz_last_error_message(data, capacity);
        return $"{operation}: {Marshal.PtrToStringUTF8((nint)data)}";
    }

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
        khaoz_gpu_kind.KHAOZ_GPU_KIND_TEXTURE => "texture",
        khaoz_gpu_kind.KHAOZ_GPU_KIND_SAMPLER => "sampler",
        khaoz_gpu_kind.KHAOZ_GPU_KIND_SHADER_PROGRAM => "shader program",
        khaoz_gpu_kind.KHAOZ_GPU_KIND_RESOURCE_LAYOUT => "resource layout",
        khaoz_gpu_kind.KHAOZ_GPU_KIND_RESOURCE_SET => "resource set",
        khaoz_gpu_kind.KHAOZ_GPU_KIND_GRAPHICS_PIPELINE => "graphics pipeline",
        khaoz_gpu_kind.KHAOZ_GPU_KIND_FRAMEBUFFER => "framebuffer",
        _ => "resource",
    };
}
