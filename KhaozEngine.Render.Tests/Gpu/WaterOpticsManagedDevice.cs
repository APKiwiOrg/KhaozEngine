using System;
using System.Collections.Generic;
using KhaozEngine.Gpu;

namespace KhaozEngine.Tests.Gpu;

internal sealed class WaterOpticsManagedDevice(IGpuDevice inner) : IGpuDevice, IGpuResourceFactory
{
    readonly Dictionary<IGpuResourceLayout, int> _waterBindings = [];
    internal IGpuTexture? LastR32Upload { get; private set; }
    internal IGpuBuffer? WaterUniformBuffer { get; private set; }

    internal IGpuTexture? TakeR32Upload()
    {
        IGpuTexture? texture = LastR32Upload;
        LastR32Upload = null;
        return texture;
    }

    public IGpuResourceLayout CreateResourceLayout(in GpuResourceLayoutDescription description)
    {
        IGpuResourceLayout layout = inner.Factory.CreateResourceLayout(in description);
        for (int index = 0; index < description.Elements.Length; index++)
        {
            var element = description.Elements[index];
            if (element.Name == "Water" && element.Kind == GpuResourceKind.UniformBuffer)
                _waterBindings.Add(layout, index);
        }
        return layout;
    }

    public IGpuResourceSet CreateResourceSet(in GpuResourceSetDescription description)
    {
        IGpuResourceSet set = inner.Factory.CreateResourceSet(in description);
        if (_waterBindings.TryGetValue(description.Layout, out int index)
            && description.Resources[index] is GpuBufferRange range)
            WaterUniformBuffer = range.Buffer;
        return set;
    }

    public void UpdateTexture(IGpuTexture texture, byte[] data, uint x, uint y, uint width, uint height)
    {
        inner.UpdateTexture(texture, data, x, y, width, height);
        if (texture.Format == GpuPixelFormat.R32Float) LastR32Upload = texture;
    }

    public GpuBackendKind Backend => inner.Backend;
    public GpuCapabilities Capabilities => inner.Capabilities;
    public GpuDeviceDiagnostics Diagnostics => inner.Diagnostics;
    public GpuDeviceCounters Counters => inner.Counters;
    public IGpuResourceFactory Factory => this;
    public IGpuFramebuffer? SwapchainFramebuffer => inner.SwapchainFramebuffer;
    public IGpuSampler PointSampler => inner.PointSampler;
    public IGpuSampler LinearSampler => inner.LinearSampler;
    public bool SyncToVerticalBlank { get => inner.SyncToVerticalBlank; set => inner.SyncToVerticalBlank = value; }
    public void Submit(IGpuCommandList commands) => inner.Submit(commands);
    public void Submit(IGpuCommandList commands, IGpuFence fence) => inner.Submit(commands, fence);
    public void Submit(IGpuCommandList commands, ReadOnlySpan<IGpuFence> completions) => inner.Submit(commands, completions);
    public void WaitForIdle() => inner.WaitForIdle();
    public bool TryReadBuffer(IGpuBuffer buffer, IGpuFence completion, uint offsetBytes, Span<byte> destination) =>
        inner.TryReadBuffer(buffer, completion, offsetBytes, destination);
    public void UpdateBuffer<T>(IGpuBuffer buffer, uint offset, ReadOnlySpan<T> data) where T : unmanaged =>
        inner.UpdateBuffer(buffer, offset, data);
    public void UpdateBuffer<T>(IGpuBuffer buffer, uint offset, T[] data) where T : unmanaged => inner.UpdateBuffer(buffer, offset, data);
    public void UpdateBuffer<T>(IGpuBuffer buffer, uint offset, in T data) where T : unmanaged => inner.UpdateBuffer(buffer, offset, in data);
    public void UpdateTexture(IGpuTexture texture, byte[] data, uint x, uint y, uint width, uint height, uint mip, uint layer) =>
        inner.UpdateTexture(texture, data, x, y, width, height, mip, layer);
    public MappedData Map(IGpuTexture texture, GpuMapMode mode) => inner.Map(texture, mode);
    public MappedData Map(IGpuBuffer buffer, GpuMapMode mode) => inner.Map(buffer, mode);
    public void Unmap(IGpuTexture texture) => inner.Unmap(texture);
    public void Unmap(IGpuBuffer buffer) => inner.Unmap(buffer);
    public void ResizeSwapchain(uint width, uint height) => inner.ResizeSwapchain(width, height);
    public void Present() => inner.Present();
    public void Dispose() { }

    public IGpuBuffer CreateBuffer(in GpuBufferDescription description) => inner.Factory.CreateBuffer(in description);
    public IGpuTexture CreateTexture(in GpuTextureDescription description) => inner.Factory.CreateTexture(in description);
    public IGpuFramebuffer CreateFramebuffer(IGpuTexture? depth, params IGpuTexture[] color) => inner.Factory.CreateFramebuffer(depth, color);
    public IGpuSampler CreateSampler(in GpuSamplerDescription description) => inner.Factory.CreateSampler(in description);
    public IGpuShaderSet CreateShaders(GpuShaderProgram program) => inner.Factory.CreateShaders(program);
    public IGpuComputeShader CreateComputeShader(GpuComputeProgram program) => inner.Factory.CreateComputeShader(program);
    public IGpuPipeline CreateGraphicsPipeline(in GpuPipelineDescription description) => inner.Factory.CreateGraphicsPipeline(in description);
    public IGpuComputePipeline CreateComputePipeline(in GpuComputePipelineDescription description) => inner.Factory.CreateComputePipeline(in description);
    public IGpuCommandList CreateCommandList() => inner.Factory.CreateCommandList();
    public IGpuFence CreateFence() => inner.Factory.CreateFence();
    public IGpuTimestampPool CreateTimestampPool(uint capacity) => inner.Factory.CreateTimestampPool(capacity);
}
