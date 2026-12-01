using System;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Gpu.Vulkan.Internal.Cpp.CppGpuCall;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Gpu.Vulkan.Internal.Cpp;

internal sealed unsafe partial class CppGpuFactory(CppGpuDevice device) : IGpuResourceFactory
{
    public IGpuBuffer CreateBuffer(in GpuBufferDescription d)
    {
        if ((d.Usage & GpuBufferUsage.StructuredBufferReadWrite) != 0)
            throw Unsupported(nameof(GpuBufferUsage.StructuredBufferReadWrite));

        var desc = new khaoz_gpu_buffer_desc
        {
            size = (uint)sizeof(khaoz_gpu_buffer_desc),
            version = KHAOZ_GPU_DESCRIPTOR_VERSION,
            size_bytes = d.SizeInBytes,
            usage = (uint)d.Usage,
        };
        ulong handle;
        khaoz_gpu_refusal refusal;
        Check(khaoz_gpu_buffer_create(device.Handle, &desc, &handle, &refusal), in refusal, nameof(CreateBuffer), nameof(d));
        return new CppGpuBuffer(device, handle, d.SizeInBytes);
    }

    public IGpuCommandList CreateCommandList()
    {
        ulong handle;
        khaoz_gpu_refusal refusal;
        Check(khaoz_gpu_commands_create(device.Handle, &handle, &refusal), in refusal, nameof(CreateCommandList));
        return new CppGpuCommands(device, handle);
    }

    public IGpuFence CreateFence()
    {
        ulong handle;
        khaoz_gpu_refusal refusal;
        Check(khaoz_gpu_fence_create(device.Handle, &handle, &refusal), in refusal, nameof(CreateFence));
        return new CppGpuFence(device, handle);
    }

    public IGpuShaderSet CreateShadersFromSpirv(string vertGlsl, string fragGlsl)
        => CreateShadersFromSpirv(vertGlsl, fragGlsl, default);

    public IGpuShaderSet CreateShadersFromSpirv(string vertGlsl, string fragGlsl, GpuShaderCompileOptions vertexOptions)
    {
        GpuShaderRequestObservation.Observe(GpuBackendKind.VulkanNative, vertGlsl, fragGlsl, vertexOptions);
        throw Unsupported(nameof(CreateShadersFromSpirv));
    }

    public IGpuComputeShader CreateComputeShaderFromSpirv(string computeGlsl)
        => CreateComputeShaderFromSpirv(computeGlsl, default);

    public IGpuComputeShader CreateComputeShaderFromSpirv(string computeGlsl, GpuShaderCompileOptions options)
    {
        GpuShaderRequestObservation.Observe(GpuBackendKind.VulkanNative, computeGlsl, options);
        throw Unsupported(nameof(CreateComputeShaderFromSpirv));
    }

    public IGpuComputeShader CreateComputeShader(GpuComputeProgram program)
    {
        ArgumentNullException.ThrowIfNull(program);
        GpuShaderRequestObservation.Observe(GpuBackendKind.VulkanNative, program);
        throw new GpuCompiledShaderUnsupportedException(GpuCompiledShaderRefusal.CompiledProgramsUnavailable,
            program.Id, program.Variant, GetType());
    }

    public IGpuComputePipeline CreateComputePipeline(in GpuComputePipelineDescription d)
        => throw Unsupported(nameof(CreateComputePipeline));
}
