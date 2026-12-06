using System;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using static KhaozEngine.Native.Interop.khaoz_gpu_reason;

namespace KhaozEngine.Native.Interop;

internal static class NativeGpuShaderRefusal
{
    internal static Exception? Translate(in khaoz_gpu_refusal refusal, string message, string? paramName)
    {
        var stage = (GpuShaderStages)refusal.shader_stage;
        return (khaoz_gpu_reason)refusal.reason switch
        {
            KHAOZ_GPU_REASON_FLOAT_CONTROLS => new GpuShaderPolicyUnsupportedException(
                GpuShaderPolicyRefusal.FloatControlsUnavailable, stage),
            KHAOZ_GPU_REASON_SPIRV_LENGTH => SpirvValidation.InvalidLength((int)refusal.invalid_value),
            KHAOZ_GPU_REASON_SHADER_STAGE => new ShaderValidationArgumentException(
                ShaderValidationRefusal.ProgramStageMismatch, message, paramName)
            {
                Stage = stage,
                ExpectedStage = (GpuShaderStages)refusal.expected_kind,
            },
            KHAOZ_GPU_REASON_SHADER_PAYLOAD => new ShaderValidationArgumentException(
                ShaderValidationRefusal.ShaderPayloadKindUnknown, message, paramName)
            {
                Stage = stage,
                RejectedValue = refusal.invalid_value,
            },
            KHAOZ_GPU_REASON_SHADER_PAYLOAD_MISMATCH => new ShaderValidationArgumentException(
                ShaderValidationRefusal.ShaderPayloadKindsMismatch, message, paramName)
            {
                Stage = stage,
                RejectedValue = refusal.invalid_value,
                ExpectedPayloadKind = refusal.expected_kind,
            },
            KHAOZ_GPU_REASON_SHADER_ENTRY_POINT => new ShaderValidationArgumentException(
                ShaderValidationRefusal.ShaderEntryPointInvalid, message, paramName)
            {
                Stage = stage,
                ByteLength = (int)refusal.invalid_value,
            },
            KHAOZ_GPU_REASON_SHADER_PRECISION => new ShaderValidationArgumentException(
                ShaderValidationRefusal.ShaderPrecisionFlagInvalid, message, paramName)
            {
                Stage = stage,
                RejectedValue = refusal.invalid_value,
            },
            KHAOZ_GPU_REASON_MSL_SOURCE => new ShaderValidationArgumentException(
                ShaderValidationRefusal.MslSourceInvalid, message, paramName)
            {
                Stage = stage,
                ByteLength = (int)refusal.invalid_value,
            },
            KHAOZ_GPU_REASON_WORKGROUP_DIMENSION => new ShaderValidationArgumentException(
                ShaderValidationRefusal.WorkgroupDimensionInvalid, message, paramName)
            {
                Stage = stage,
                WorkgroupAxis = refusal.binding,
                RejectedValue = refusal.invalid_value,
            },
            KHAOZ_GPU_REASON_SHADER_BINDING_KIND => Binding(ShaderValidationRefusal.ShaderBindingKindInvalid,
                in refusal, message, paramName),
            KHAOZ_GPU_REASON_SHADER_BINDING_VISIBILITY => Binding(ShaderValidationRefusal.ShaderBindingVisibilityInvalid,
                in refusal, message, paramName),
            KHAOZ_GPU_REASON_SHADER_BINDING_DUPLICATE => Binding(ShaderValidationRefusal.ShaderBindingSlotDuplicate,
                in refusal, message, paramName),
            KHAOZ_GPU_REASON_METAL_BINDING_NAMESPACE => Binding(ShaderValidationRefusal.MetalBindingNamespaceMismatch,
                in refusal, message, paramName, metal: true),
            KHAOZ_GPU_REASON_METAL_BINDING_DUPLICATE => Binding(ShaderValidationRefusal.MetalBindingIndexDuplicate,
                in refusal, message, paramName, metal: true),
            _ => null,
        };
    }

    internal static ShaderValidationException? TranslateMetalGraphics(in khaoz_gpu_refusal refusal, string message,
        GpuShaderProgram program)
    {
        var stage = (GpuShaderStages)refusal.shader_stage;
        string entry = stage == GpuShaderStages.Vertex ? program.Vertex.EntryPoint : program.Fragment.EntryPoint;
        return (khaoz_gpu_reason)refusal.reason == KHAOZ_GPU_REASON_METAL_RENDER_PIPELINE_REJECTED
            ? new(ShaderValidationRefusal.MetalGraphicsPipelineRejected, message)
            {
                Label = program.Id,
                PipelineKind = "graphics",
                Diagnostic = refusal.invalid_value != 0 ? message : null,
                NativeDiagnosticMissing = refusal.invalid_value == 0,
            }
            : TranslateMetalStage(in refusal, message, program.Id, entry);
    }

    internal static ShaderValidationException? TranslateMetalStage(in khaoz_gpu_refusal refusal, string message,
        string label, string entry)
    {
        var stage = (GpuShaderStages)refusal.shader_stage;
        return (khaoz_gpu_reason)refusal.reason switch
        {
            KHAOZ_GPU_REASON_METAL_LIBRARY_REJECTED => new(ShaderValidationRefusal.MetalLibraryRejected, message)
            {
                Label = label,
                Stage = stage,
                EntryPoint = entry,
                SourceOrigin = "bundled MSL",
                Diagnostic = refusal.invalid_value != 0 ? message : null,
                NativeDiagnosticMissing = refusal.invalid_value == 0,
            },
            KHAOZ_GPU_REASON_METAL_FUNCTION_MISSING => new(ShaderValidationRefusal.MetalLibraryFunctionMissing, message)
            {
                Label = label,
                Stage = stage,
                EntryPoint = entry,
                Policy = "M-S5",
            },
            _ => null,
        };
    }

    internal static Exception? TranslateMetalPipeline(in khaoz_gpu_refusal refusal, string message,
        GpuShaderProgram program, string paramName)
        => TranslateMetalBinding(in refusal, message, paramName) ?? TranslateMetalGraphics(in refusal, message, program);

    internal static Exception? TranslateMetalBinding(in khaoz_gpu_refusal refusal, string message, string paramName)
    {
        var stage = (GpuShaderStages)refusal.shader_stage;
        return (khaoz_gpu_reason)refusal.reason switch
        {
            KHAOZ_GPU_REASON_SHADER_BINDING_VISIBILITY => new ShaderValidationArgumentException(
                ShaderValidationRefusal.ShaderBindingVisibilityInvalid, message, paramName)
            {
                Stage = (GpuShaderStages)refusal.invalid_value,
                ExpectedStage = stage,
                Set = (uint)refusal.expected_owner,
                Binding = refusal.binding,
                ResourceKind = (GpuResourceKind)refusal.actual_kind,
            },
            KHAOZ_GPU_REASON_PIPELINE_BINDINGS when stage is GpuShaderStages.Vertex or GpuShaderStages.Fragment or GpuShaderStages.Compute
                => new ShaderValidationArgumentException(ShaderValidationRefusal.MetalBindingIndexInvalid, message, paramName)
                {
                    Stage = stage,
                    MetalNamespace = refusal.expected_kind,
                    MetalIndex = refusal.invalid_value,
                },
            _ => null,
        };
    }

    static ShaderValidationArgumentException Binding(ShaderValidationRefusal reason, in khaoz_gpu_refusal refusal,
        string message, string? paramName, bool metal = false)
        => new(reason, message, paramName)
        {
            Stage = (GpuShaderStages)refusal.shader_stage,
            Set = (uint)refusal.expected_owner,
            Binding = refusal.binding,
            ResourceKind = (GpuResourceKind)refusal.actual_kind,
            MetalNamespace = metal ? refusal.expected_kind : null,
            MetalIndex = metal ? refusal.invalid_value : null,
        };
}
