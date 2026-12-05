using System;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Gpu.Metal.Internal.Cpp.CppMetalCall;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Gpu.Metal.MetalCandidateOperationRefusal;

namespace KhaozEngine.Gpu.Metal.Internal.Cpp;

internal sealed unsafe partial class CppMetalFactory(CppMetalDevice device) : IGpuResourceFactory
{
    public IGpuBuffer CreateBuffer(in GpuBufferDescription d)
    {
        ulong owner = device.RequireHandle();
        MetalBufferPolicy.RequireCreatable(d.Usage);
        var request = new khaoz_gpu_buffer_desc
        {
            size = (uint)sizeof(khaoz_gpu_buffer_desc),
            version = KHAOZ_GPU_DESCRIPTOR_VERSION,
            size_bytes = d.SizeInBytes,
            usage = (uint)d.Usage,
        };
        khaoz_gpu_refusal refusal;
        ulong handle;
        Check(khaoz_gpu_buffer_create(owner, &request, &handle, &refusal), in refusal, nameof(CreateBuffer), nameof(d));
        return new CppMetalBuffer(device, handle, in d);
    }
    public IGpuShaderSet CreateShadersFromSpirv(string vertGlsl, string fragGlsl)
        => CreateShadersFromSpirv(vertGlsl, fragGlsl, default);

    public IGpuShaderSet CreateShadersFromSpirv(string vertGlsl, string fragGlsl, GpuShaderCompileOptions vertexOptions)
    {
        GpuShaderRequestObservation.Observe(device.Backend, vertGlsl, fragGlsl, vertexOptions);
        throw device.Unsupported(GraphicsShaderNotImplemented);
    }
    public IGpuComputeShader CreateComputeShader(GpuComputeProgram program)
    {
        device.RequireLive();
        ArgumentNullException.ThrowIfNull(program);
        GpuShaderRequestObservation.Observe(device.Backend, program);
        throw CompiledProgramUnavailable(program.Id, program.Variant, nameof(CreateComputeShader));
    }

    GpuCompiledShaderUnsupportedException CompiledProgramUnavailable(string id, string variant, string command)
        => new(GpuCompiledShaderRefusal.CompiledProgramsUnavailable, id, variant, GetType())
        {
            Backend = device.Backend,
            Command = command,
        };

    public IGpuComputeShader CreateComputeShaderFromSpirv(string computeGlsl)
        => CreateComputeShaderFromSpirv(computeGlsl, default);

    public IGpuComputeShader CreateComputeShaderFromSpirv(string computeGlsl, GpuShaderCompileOptions options)
    {
        GpuShaderRequestObservation.Observe(device.Backend, computeGlsl, options);
        throw device.Unsupported(ComputeNotImplemented);
    }
    public IGpuComputePipeline CreateComputePipeline(in GpuComputePipelineDescription d)
        => throw device.Unsupported(ComputeNotImplemented);
    public IGpuCommandList CreateCommandList()
    {
        khaoz_gpu_refusal refusal;
        ulong handle;
        Check(khaoz_gpu_commands_create(device.RequireHandle(), &handle, &refusal), in refusal, nameof(CreateCommandList));
        return new CppMetalCommands(device, handle);
    }

    public IGpuFence CreateFence()
    {
        khaoz_gpu_refusal refusal;
        ulong handle;
        Check(khaoz_gpu_fence_create(device.RequireHandle(), &handle, &refusal), in refusal, nameof(CreateFence));
        return new CppMetalFence(device, handle);
    }
    public IGpuTimestampPool CreateTimestampPool(uint capacity) => device.CreateTimestampPool(capacity);
}
