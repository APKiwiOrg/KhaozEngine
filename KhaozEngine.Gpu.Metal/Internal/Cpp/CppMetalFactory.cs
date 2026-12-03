using System;
using static KhaozEngine.Gpu.Metal.MetalCandidateOperationRefusal;

namespace KhaozEngine.Gpu.Metal.Internal.Cpp;

internal sealed class CppMetalFactory(CppMetalDevice device) : IGpuResourceFactory
{
    public IGpuBuffer CreateBuffer(in GpuBufferDescription d) => throw device.Unsupported(BufferTransferNotImplemented);
    public IGpuTexture CreateTexture(in GpuTextureDescription d) => throw device.Unsupported(GraphicsResourcesNotImplemented);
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
    public IGpuCommandList CreateCommandList() => throw device.Unsupported(RecordingNotImplemented);
    public IGpuFence CreateFence() => throw device.Unsupported(RecordingNotImplemented);
    public IGpuTimestampPool CreateTimestampPool(uint capacity) => device.CreateTimestampPool(capacity);
}
