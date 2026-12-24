using System;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Gpu.Vulkan.Internal.Cpp.CppGpuCall;
using static KhaozEngine.Native.Interop.khaoz_gpu_shader_payload_kind;
using static KhaozEngine.Native.Interop.khaoz_gpu_shader_stage;
using static KhaozEngine.Native.Interop.khaoz_gpu_reason;

namespace KhaozEngine.Gpu.Vulkan.Internal.Cpp;

internal sealed unsafe partial class CppGpuFactory
{
    public IGpuComputeShader CreateComputeShader(GpuComputeProgram program)
    {
        ArgumentNullException.ThrowIfNull(program);
        GpuShaderRequestObservation.Observe(GpuBackendKind.VulkanNative, program);
        if (program.PreciseMath && !device.Capabilities.SupportsShaderFloatControls)
            throw new GpuShaderPolicyUnsupportedException(GpuShaderPolicyRefusal.FloatControlsUnavailable, GpuShaderStages.Compute);

        ReadOnlySpan<byte> spirv = program.Compute.Spirv.Span;
        if (program.PreciseMath)
            spirv = SpirvPreciseMath.Declare(spirv.ToArray());

        var bindings = new khaoz_gpu_shader_binding_v2[program.Bindings.Count];
        for (int index = 0; index < bindings.Length; index++)
        {
            GpuShaderBinding binding = program.Bindings[index];
            bindings[index] = NativeGpuShader.Binding((uint)binding.Set, (uint)binding.Binding,
                (khaoz_gpu_resource_kind)binding.Kind, (uint)KHAOZ_GPU_SHADER_COMPUTE, (uint)binding.MetalIndex);
        }

        var identity = VulkanShaderIdentity.CandidateProgram(program, spirv);
        var (status, handle, refusal) = NativeGpuShader.CreateCompute(device.Handle, KHAOZ_GPU_SHADER_PAYLOAD_SPIRV,
            spirv, VulkanPipelineApi.SpirvEntryPoint[..^1], bindings,
            (program.ThreadGroupSizeX, program.ThreadGroupSizeY, program.ThreadGroupSizeZ), program.PreciseMath);
        if (NativeGpuApi.IsUnsupported(status, in refusal))
            throw new GpuCompiledShaderUnsupportedException(GpuCompiledShaderRefusal.CompiledProgramsUnavailable,
                program.Id, program.Variant, GetType());

        device.Check(status, in refusal, nameof(CreateComputeShader), nameof(program), kind: "compute program");
        return new CppGpuComputeShader(device, handle, program, identity);
    }

    public IGpuComputePipeline CreateComputePipeline(in GpuComputePipelineDescription d)
    {
        const string context = "a native Vulkan compute pipeline";
        var shader = CppGpuComputeShader.RequireShader(d.Shader, context);
        var declared = d.ResourceLayouts ?? [];
        var layouts = Array.ConvertAll(declared, layout => CppGpuResourceLayout.RequireLayout(layout, context));
        var descriptions = Array.ConvertAll(layouts, layout => new GpuResourceLayoutDescription(layout.Elements.ToArray()));
        GpuShaderBindingCheck.RequireMatches(shader.Program, descriptions);

        var handles = Array.ConvertAll(layouts, layout => layout.Handle);
        var identity = VulkanPipelineIdentity.CandidateCompute(shader.DiagnosticIdentity, descriptions,
            (shader.ThreadGroupSizeX, shader.ThreadGroupSizeY, shader.ThreadGroupSizeZ));
        var construction = device.PipelineEvidence.Construction(identity, (Silk.NET.Vulkan.PipelineCreateFlags)0);
        var (status, handle, refusal) = NativeGpuCompute.CreatePipeline(device.Handle, shader.Handle, handles);
        CheckPipelineLimits(in refusal, nameof(CreateComputePipeline));
        if (refusal.reason == (uint)KHAOZ_GPU_REASON_PIPELINE_BINDINGS)
            throw new ShaderValidationException(ShaderValidationRefusal.BundleLayoutMismatch, Message(nameof(CreateComputePipeline)))
            {
                Label = shader.Program.Id,
                Stage = GpuShaderStages.Compute,
                Set = (int)refusal.invalid_value,
                Binding = (int)refusal.binding,
            };
        device.Check(status, in refusal, nameof(CreateComputePipeline), "shader", "compute program");
        return new CppGpuComputePipeline(device, handle, construction);
    }
}

internal sealed class CppGpuComputeShader(CppGpuDevice owner, ulong handle, GpuComputeProgram program,
    VulkanShaderIdentity diagnosticIdentity)
    : CppGpuResource(owner, handle, "compute program"), IGpuComputeShader
{
    public uint ThreadGroupSizeX { get; } = program.ThreadGroupSizeX;
    public uint ThreadGroupSizeY { get; } = program.ThreadGroupSizeY;
    public uint ThreadGroupSizeZ { get; } = program.ThreadGroupSizeZ;
    internal GpuComputeProgram Program { get; } = program;
    internal VulkanShaderIdentity DiagnosticIdentity { get; } = diagnosticIdentity;

    internal static CppGpuComputeShader RequireShader(IGpuComputeShader? shader, string context)
        => shader as CppGpuComputeShader
            ?? throw new GpuResourceOwnershipArgumentException(shader is null ? GpuResourceOwnershipRefusal.MissingResource
                : GpuResourceOwnershipRefusal.ForeignBackend, "The compute shader belongs to another backend.", nameof(shader))
            {
                ExpectedBackend = GpuBackendKind.VulkanNative,
                ActualType = shader?.GetType(),
                ExpectedType = typeof(CppGpuComputeShader),
                Context = context,
                ResourceKind = "compute shader",
            };
}

internal sealed class CppGpuComputePipeline(CppGpuDevice owner, ulong handle, GpuPipelineConstructionIdentity construction)
    : CppGpuDiagnosticPipeline(owner, handle, "compute pipeline", construction), IGpuComputePipeline
{
    internal ulong HandleOrNone => HandleOrZero;

    internal ulong BindingHandle
    {
        get
        {
            ulong token = HandleOrZero;
            return token != 0 ? token : throw ReleasedBinding();
        }
    }

    internal static GpuResourceOwnershipDisposedException ReleasedBinding()
        => new(GpuResourceOwnershipRefusal.NativeHandleReleased, "VkPipeline", "The compute pipeline has been disposed.")
        {
            NativeHandleKind = "VkPipeline",
            ResourceKind = "compute pipeline",
            Context = "binding compute pipeline",
        };
}
