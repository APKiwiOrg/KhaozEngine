using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Gpu;

namespace KhaozEngine.Tests.Gpu;

internal sealed class SceneGpuCreationRecorder : IGpuDevice, INativeGpuToken
{
    readonly List<string> _creations = new();
    readonly IGpuDevice _device;

    internal SceneGpuCreationRecorder(IGpuDevice device)
    {
        _device = device;
        Factory = new RecordingFactory(device.Factory, _creations);
    }

    internal string[] TakeCreations()
    {
        var result = _creations.ToArray();
        _creations.Clear();
        return result;
    }

    /// <summary>The next write into a buffer throws this once.</summary>
    internal Exception? RefuseBufferWrite { get; set; }

    void CheckBufferWrite()
    {
        if (RefuseBufferWrite is not { } refusal) return;
        RefuseBufferWrite = null;
        throw refusal;
    }

    public ulong NativeToken => ((INativeGpuToken)_device).NativeToken;
    public GpuBackendKind Backend => _device.Backend;
    public GpuCapabilities Capabilities => _device.Capabilities;
    public IGpuResourceFactory Factory { get; }
    public IGpuFramebuffer? SwapchainFramebuffer => _device.SwapchainFramebuffer;
    public IGpuSampler PointSampler => _device.PointSampler;
    public IGpuSampler LinearSampler => _device.LinearSampler;
    public bool SyncToVerticalBlank { get => _device.SyncToVerticalBlank; set => _device.SyncToVerticalBlank = value; }
    public void Submit(IGpuCommandList cl) => _device.Submit(cl);
    public void Submit(IGpuCommandList cl, IGpuFence fence) => _device.Submit(cl, fence);
    public void Submit(IGpuCommandList cl, ReadOnlySpan<IGpuFence> completions) => _device.Submit(cl, completions);
    public void WaitForIdle() => _device.WaitForIdle();
    public void UpdateBuffer<T>(IGpuBuffer b, uint offset, ReadOnlySpan<T> data) where T : unmanaged
    {
        CheckBufferWrite();
        _device.UpdateBuffer(b, offset, data);
    }

    public void UpdateBuffer<T>(IGpuBuffer b, uint offset, T[] data) where T : unmanaged =>
        _device.UpdateBuffer(b, offset, data);
    public void UpdateBuffer<T>(IGpuBuffer b, uint offset, in T data) where T : unmanaged =>
        _device.UpdateBuffer(b, offset, in data);
    public void UpdateTexture(IGpuTexture texture, byte[] data, uint x, uint y, uint width, uint height) =>
        _device.UpdateTexture(texture, data, x, y, width, height);
    public void UpdateTexture(IGpuTexture texture, byte[] data, uint x, uint y, uint width, uint height,
        uint mipLevel, uint arrayLayer) => _device.UpdateTexture(texture, data, x, y, width, height, mipLevel, arrayLayer);
    public MappedData Map(IGpuTexture staging, GpuMapMode mode) => _device.Map(staging, mode);
    public void Unmap(IGpuTexture staging) => _device.Unmap(staging);
    public MappedData Map(IGpuBuffer staging, GpuMapMode mode) => _device.Map(staging, mode);
    public void Unmap(IGpuBuffer staging) => _device.Unmap(staging);
    public void ResizeSwapchain(uint width, uint height) => _device.ResizeSwapchain(width, height);
    public void Present() => _device.Present();
    public void Dispose() { }

    sealed class RecordingFactory(IGpuResourceFactory inner, List<string> creations) : IGpuResourceFactory
    {
        T Track<T>(string name, T resource)
        {
            creations.Add(name);
            return resource;
        }

        public IGpuBuffer CreateBuffer(in GpuBufferDescription d) =>
            Track($"Buffer {d.Usage} {d.SizeInBytes} bytes", inner.CreateBuffer(in d));
        public IGpuTexture CreateTexture(in GpuTextureDescription d) =>
            Track($"Texture {d.Format} {d.Width}x{d.Height} {d.MipLevels} mips {d.ArrayLayers} layers", inner.CreateTexture(in d));
        public IGpuFramebuffer CreateFramebuffer(IGpuTexture? depth, params IGpuTexture[] colour) =>
            Track("Framebuffer", inner.CreateFramebuffer(depth, colour));
        public IGpuSampler CreateSampler(in GpuSamplerDescription d) => Track($"Sampler {d.Filter}", inner.CreateSampler(in d));
        public IGpuResourceLayout CreateResourceLayout(in GpuResourceLayoutDescription d) =>
            Track($"Layout {string.Join(", ", d.Elements.Select(element => element.Name))}", inner.CreateResourceLayout(in d));
        public IGpuResourceSet CreateResourceSet(in GpuResourceSetDescription d) => Track("Resource set", inner.CreateResourceSet(in d));
        public IGpuShaderSet CreateShaders(GpuShaderProgram program) => Track($"Shaders {program.Id}", inner.CreateShaders(program));
        public IGpuComputeShader CreateComputeShader(GpuComputeProgram program) =>
            Track($"Compute shader {program.Id}", inner.CreateComputeShader(program));
        public IGpuPipeline CreateGraphicsPipeline(in GpuPipelineDescription d) =>
            Track("Graphics pipeline", inner.CreateGraphicsPipeline(in d));
        public IGpuComputePipeline CreateComputePipeline(in GpuComputePipelineDescription d) =>
            Track("Compute pipeline", inner.CreateComputePipeline(in d));
        public IGpuCommandList CreateCommandList() => Track("Command list", inner.CreateCommandList());
        public IGpuFence CreateFence() => Track("Fence", inner.CreateFence());
        public IGpuTimestampPool CreateTimestampPool(uint capacity) => Track("Timestamp pool", inner.CreateTimestampPool(capacity));
    }
}
