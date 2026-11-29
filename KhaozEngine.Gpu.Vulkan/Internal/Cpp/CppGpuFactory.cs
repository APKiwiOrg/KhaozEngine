using System;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Gpu.Vulkan.Internal.Cpp.CppGpuCall;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Gpu.Vulkan.Internal.Cpp;

internal sealed unsafe class CppGpuFactory(CppGpuDevice device) : IGpuResourceFactory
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

    public IGpuTexture CreateTexture(in GpuTextureDescription d) => throw Unsupported(nameof(CreateTexture));
    public IGpuFramebuffer CreateFramebuffer(IGpuTexture? depth, params IGpuTexture[] colour)
        => throw Unsupported(nameof(CreateFramebuffer));

    public IGpuSampler CreateSampler(in GpuSamplerDescription d) => throw Unsupported(nameof(CreateSampler));
    public IGpuResourceLayout CreateResourceLayout(in GpuResourceLayoutDescription d)
        => throw Unsupported(nameof(CreateResourceLayout));

    public IGpuResourceSet CreateResourceSet(in GpuResourceSetDescription d) => throw Unsupported(nameof(CreateResourceSet));
    public IGpuShaderSet CreateShadersFromSpirv(string vertGlsl, string fragGlsl) => throw Unsupported(nameof(CreateShadersFromSpirv));
    public IGpuShaderSet CreateShadersFromSpirv(string vertGlsl, string fragGlsl, GpuShaderCompileOptions vertexOptions)
        => throw Unsupported(nameof(CreateShadersFromSpirv));

    public IGpuShaderSet CreateShaders(GpuShaderProgram program) => throw Unsupported(nameof(CreateShaders));
    public IGpuComputeShader CreateComputeShaderFromSpirv(string computeGlsl) => throw Unsupported(nameof(CreateComputeShaderFromSpirv));
    public IGpuComputeShader CreateComputeShaderFromSpirv(string computeGlsl, GpuShaderCompileOptions options)
        => throw Unsupported(nameof(CreateComputeShaderFromSpirv));

    public IGpuPipeline CreateGraphicsPipeline(in GpuPipelineDescription d) => throw Unsupported(nameof(CreateGraphicsPipeline));
    public IGpuComputePipeline CreateComputePipeline(in GpuComputePipelineDescription d)
        => throw Unsupported(nameof(CreateComputePipeline));
}
