using System;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Gpu.Vulkan.Internal.Cpp.CppGpuCall;
using static KhaozEngine.Native.Interop.khaoz_gpu_shader_payload_kind;
using static KhaozEngine.Native.Interop.khaoz_gpu_shader_stage;

namespace KhaozEngine.Gpu.Vulkan.Internal.Cpp;

internal sealed unsafe partial class CppGpuFactory
{
    public IGpuComputeShader CreateComputeShader(GpuComputeProgram program)
    {
        ArgumentNullException.ThrowIfNull(program);
        GpuShaderRequestObservation.Observe(GpuBackendKind.VulkanNative, program);

        var bindings = new khaoz_gpu_shader_binding_v2[program.Bindings.Count];
        for (int index = 0; index < bindings.Length; index++)
        {
            GpuShaderBinding binding = program.Bindings[index];
            bindings[index] = NativeGpuShader.Binding((uint)binding.Set, (uint)binding.Binding,
                (khaoz_gpu_resource_kind)binding.Kind, (uint)KHAOZ_GPU_SHADER_COMPUTE, (uint)binding.MetalIndex);
        }

        var (status, handle, refusal) = NativeGpuShader.CreateCompute(device.Handle, KHAOZ_GPU_SHADER_PAYLOAD_SPIRV,
            program.Compute.Spirv.Span, VulkanPipelineApi.SpirvEntryPoint[..^1], bindings,
            (program.ThreadGroupSizeX, program.ThreadGroupSizeY, program.ThreadGroupSizeZ), preciseMath: false);
        if (NativeGpuApi.IsUnsupported(status, in refusal))
            throw new GpuCompiledShaderUnsupportedException(GpuCompiledShaderRefusal.CompiledProgramsUnavailable,
                program.Id, program.Variant, GetType());

        Check(status, in refusal, nameof(CreateComputeShader), nameof(program), kind: "compute program");
        return new CppGpuComputeShader(device, handle, program);
    }
}

internal sealed class CppGpuComputeShader(CppGpuDevice owner, ulong handle, GpuComputeProgram program)
    : CppGpuResource(owner, handle, "compute program"), IGpuComputeShader
{
    public uint ThreadGroupSizeX { get; } = program.ThreadGroupSizeX;
    public uint ThreadGroupSizeY { get; } = program.ThreadGroupSizeY;
    public uint ThreadGroupSizeZ { get; } = program.ThreadGroupSizeZ;
}
