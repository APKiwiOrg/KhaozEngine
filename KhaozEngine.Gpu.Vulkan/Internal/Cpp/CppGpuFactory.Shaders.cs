using System;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Gpu.Vulkan.Internal.Cpp.CppGpuCall;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Gpu.Vulkan.Internal.Cpp;

internal sealed unsafe partial class CppGpuFactory
{
    // Slang uses "main" for SPIR-V unless the build passes -fvk-use-entrypoint-name.
    internal static ReadOnlySpan<byte> SpirvEntryPoint => "main\0"u8;

    public IGpuShaderSet CreateShaders(GpuShaderProgram program)
    {
        ArgumentNullException.ThrowIfNull(program);
        GpuShaderRequestObservation.Observe(GpuBackendKind.VulkanNative, program);
        if (program.VertexPreciseMath && !device.Capabilities.SupportsShaderFloatControls)
            throw new GpuShaderPolicyUnsupportedException(GpuShaderPolicyRefusal.FloatControlsUnavailable, GpuShaderStages.Vertex);

        ReadOnlySpan<byte> vertex = program.Vertex.Spirv.Span;
        ReadOnlySpan<byte> fragment = program.Fragment.Spirv.Span;
        SpirvValidation.RequireLength(vertex.Length);
        SpirvValidation.RequireLength(fragment.Length);
        if (program.VertexPreciseMath)
            vertex = SpirvPreciseMath.Declare(vertex.ToArray());

        var identity = VulkanShaderIdentity.CandidateProgram(program, vertex);
        ReadOnlySpan<byte> entry = SpirvEntryPoint;
        var bindings = new khaoz_gpu_shader_binding[program.Bindings.Count];
        for (int i = 0; i < bindings.Length; i++)
        {
            var binding = program.Bindings[i];
            bindings[i] = new khaoz_gpu_shader_binding
            {
                size = (uint)sizeof(khaoz_gpu_shader_binding),
                version = KHAOZ_GPU_DESCRIPTOR_VERSION,
                set = (uint)binding.Set,
                binding = (uint)binding.Binding,
                kind = (uint)binding.Kind,
            };
        }

        fixed (byte* vertexCode = vertex, fragmentCode = fragment, entryPoint = entry)
        fixed (khaoz_gpu_shader_binding* bindingList = bindings)
        {
            var vertexStage = Stage(vertexCode, vertex.Length, entryPoint, entry.Length - 1, program.VertexPreciseMath);
            var fragmentStage = Stage(fragmentCode, fragment.Length, entryPoint, entry.Length - 1, false);
            var desc = new khaoz_gpu_shader_program_desc
            {
                size = (uint)sizeof(khaoz_gpu_shader_program_desc),
                version = KHAOZ_GPU_DESCRIPTOR_VERSION,
                vertex = &vertexStage,
                fragment = &fragmentStage,
                bindings = bindingList,
                binding_count = (uint)bindings.Length,
            };
            ulong handle;
            khaoz_gpu_refusal refusal;
            device.Check(khaoz_gpu_shader_program_create(device.Handle, &desc, &handle, &refusal),
                in refusal, nameof(CreateShaders), nameof(program));
            return new CppGpuShaderSet(device, handle, program, identity);
        }
    }

    static khaoz_gpu_shader_stage_desc Stage(byte* code, int length, byte* entry, int entryLength, bool precise)
        => new()
        {
            size = (uint)sizeof(khaoz_gpu_shader_stage_desc),
            version = KHAOZ_GPU_DESCRIPTOR_VERSION,
            spirv = code,
            spirv_bytes = (uint)length,
            entry_point = (sbyte*)entry,
            entry_point_bytes = (uint)entryLength,
            precise = precise ? 1u : 0u,
        };
}

internal sealed class CppGpuShaderSet(CppGpuDevice owner, ulong handle, GpuShaderProgram program, VulkanShaderIdentity identity)
    : CppGpuResource(owner, handle, "shader program"), IGpuShaderSetProgram
{
    internal GpuShaderProgram Program { get; } = program;
    GpuShaderProgram? IGpuShaderSetProgram.Program => Program;
    internal VulkanShaderIdentity DiagnosticIdentity { get; } = identity;

    internal static CppGpuShaderSet RequirePipelineShaders(IGpuShaderSet? shaders, string context)
        => shaders as CppGpuShaderSet
            ?? throw new GpuResourceOwnershipArgumentException(shaders is null ? GpuResourceOwnershipRefusal.MissingResource
                : GpuResourceOwnershipRefusal.ForeignBackend, "The shader set belongs to another backend.", nameof(shaders))
            {
                ExpectedBackend = GpuBackendKind.VulkanNative,
                ActualType = shaders?.GetType(),
                ExpectedType = typeof(CppGpuShaderSet),
                Context = context,
                ResourceKind = "shader set",
            };
}
