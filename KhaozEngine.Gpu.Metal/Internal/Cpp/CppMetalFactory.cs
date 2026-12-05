using System;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Gpu.Metal.Internal.Cpp.CppMetalCall;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Gpu.Metal.MetalCandidateOperationRefusal;

namespace KhaozEngine.Gpu.Metal.Internal.Cpp;

internal sealed unsafe class CppMetalFactory(CppMetalDevice device) : IGpuResourceFactory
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
    public IGpuTexture CreateTexture(in GpuTextureDescription d)
        => throw device.Unsupported((d.Usage & GpuTextureUsage.Staging) != 0
            ? TextureTransferNotImplemented : GraphicsResourcesNotImplemented);
    public IGpuFramebuffer CreateFramebuffer(IGpuTexture? depth, params IGpuTexture[] colour)
        => throw device.Unsupported(GraphicsResourcesNotImplemented);
    public IGpuSampler CreateSampler(in GpuSamplerDescription d) => throw device.Unsupported(GraphicsResourcesNotImplemented);
    public IGpuResourceLayout CreateResourceLayout(in GpuResourceLayoutDescription d)
        => throw device.Unsupported(GraphicsResourcesNotImplemented);
    public IGpuResourceSet CreateResourceSet(in GpuResourceSetDescription d)
        => throw device.Unsupported(GraphicsResourcesNotImplemented);
    public IGpuShaderSet CreateShadersFromSpirv(string vertGlsl, string fragGlsl)
        => throw device.Unsupported(GraphicsShaderNotImplemented);
    public IGpuShaderSet CreateShadersFromSpirv(string vertGlsl, string fragGlsl, GpuShaderCompileOptions vertexOptions)
        => throw device.Unsupported(GraphicsShaderNotImplemented);
    public IGpuShaderSet CreateShaders(GpuShaderProgram program)
    {
        device.RequireLive();
        ArgumentNullException.ThrowIfNull(program);
        throw CompiledProgramUnavailable(program.Id, program.Variant, nameof(CreateShaders));
    }

    public IGpuComputeShader CreateComputeShader(GpuComputeProgram program)
    {
        device.RequireLive();
        ArgumentNullException.ThrowIfNull(program);
        throw CompiledProgramUnavailable(program.Id, program.Variant, nameof(CreateComputeShader));
    }

    GpuCompiledShaderUnsupportedException CompiledProgramUnavailable(string id, string variant, string command)
        => new(GpuCompiledShaderRefusal.CompiledProgramsUnavailable, id, variant, GetType())
        {
            Backend = device.Backend,
            Command = command,
        };

    public IGpuComputeShader CreateComputeShaderFromSpirv(string computeGlsl)
        => throw device.Unsupported(ComputeNotImplemented);
    public IGpuComputeShader CreateComputeShaderFromSpirv(string computeGlsl, GpuShaderCompileOptions options)
        => throw device.Unsupported(ComputeNotImplemented);
    public IGpuPipeline CreateGraphicsPipeline(in GpuPipelineDescription d)
        => throw device.Unsupported(GraphicsResourcesNotImplemented);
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
