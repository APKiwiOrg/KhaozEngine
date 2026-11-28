using System;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Tests.Gpu;

/// <summary>A borrowed real device whose factory refuses the configured Fine colour extent.</summary>
internal sealed class TextureRefusalGpuDevice(IGpuDevice inner, uint width, uint height) : IGpuDevice, IGpuResourceFactory
{
    public GpuBackendKind Backend => inner.Backend;
    public GpuCapabilities Capabilities => inner.Capabilities;
    public IGpuResourceFactory Factory => this;
    public IGpuFramebuffer? SwapchainFramebuffer => inner.SwapchainFramebuffer;
    public IGpuSampler PointSampler => inner.PointSampler;
    public IGpuSampler LinearSampler => inner.LinearSampler;
    public GpuDeviceDiagnostics Diagnostics => inner.Diagnostics;
    public bool SyncToVerticalBlank { get => inner.SyncToVerticalBlank; set => inner.SyncToVerticalBlank = value; }
    public void Submit(IGpuCommandList cl) => inner.Submit(cl);
    public void Submit(IGpuCommandList cl, IGpuFence fence) => inner.Submit(cl, fence);
    public void Submit(IGpuCommandList cl, ReadOnlySpan<IGpuFence> fences) => inner.Submit(cl, fences);
    public void WaitForIdle() => inner.WaitForIdle();
    public void UpdateBuffer<T>(IGpuBuffer b, uint offset, ReadOnlySpan<T> data) where T : unmanaged =>
        inner.UpdateBuffer(b, offset, data);
    public void UpdateBuffer<T>(IGpuBuffer b, uint offset, T[] data) where T : unmanaged =>
        inner.UpdateBuffer(b, offset, data);
    public void UpdateBuffer<T>(IGpuBuffer b, uint offset, in T data) where T : unmanaged =>
        inner.UpdateBuffer(b, offset, in data);
    public void UpdateTexture(IGpuTexture t, byte[] data, uint x, uint y, uint w, uint h) =>
        inner.UpdateTexture(t, data, x, y, w, h);
    public void UpdateTexture(IGpuTexture t, byte[] data, uint x, uint y, uint w, uint h, uint mip, uint layer) =>
        inner.UpdateTexture(t, data, x, y, w, h, mip, layer);
    public MappedData Map(IGpuTexture t, GpuMapMode mode) => inner.Map(t, mode);
    public MappedData Map(IGpuBuffer b, GpuMapMode mode) => inner.Map(b, mode);
    public void Unmap(IGpuTexture t) => inner.Unmap(t);
    public void Unmap(IGpuBuffer b) => inner.Unmap(b);
    public void ResizeSwapchain(uint w, uint h) => inner.ResizeSwapchain(w, h);
    public void Present() => inner.Present();
    public void Dispose() { } // The fixture owns the underlying context.
    public IGpuBuffer CreateBuffer(in GpuBufferDescription d) => inner.Factory.CreateBuffer(d);
    public IGpuTexture CreateTexture(in GpuTextureDescription d)
    {
        if (d.Width == width && d.Height == height && d.Format == TemporalFormats.HistoryColor)
            throw new InvalidOperationException("planned fine history creation failure");
        return inner.Factory.CreateTexture(d);
    }
    public IGpuFramebuffer CreateFramebuffer(IGpuTexture? depth, params IGpuTexture[] colour) =>
        inner.Factory.CreateFramebuffer(depth, colour);
    public IGpuSampler CreateSampler(in GpuSamplerDescription d) => inner.Factory.CreateSampler(d);
    public IGpuResourceLayout CreateResourceLayout(in GpuResourceLayoutDescription d) => inner.Factory.CreateResourceLayout(d);
    public IGpuResourceSet CreateResourceSet(in GpuResourceSetDescription d) => inner.Factory.CreateResourceSet(d);
    public IGpuShaderSet CreateShadersFromSpirv(string vertex, string fragment) => inner.Factory.CreateShadersFromSpirv(vertex, fragment);
    public IGpuShaderSet CreateShaders(GpuShaderProgram program) => inner.Factory.CreateShaders(program);
    public IGpuComputeShader CreateComputeShaderFromSpirv(string source) => inner.Factory.CreateComputeShaderFromSpirv(source);
    public IGpuPipeline CreateGraphicsPipeline(in GpuPipelineDescription d) => inner.Factory.CreateGraphicsPipeline(d);
    public IGpuComputePipeline CreateComputePipeline(in GpuComputePipelineDescription d) => inner.Factory.CreateComputePipeline(d);
    public IGpuCommandList CreateCommandList() => inner.Factory.CreateCommandList();
    public IGpuFence CreateFence() => inner.Factory.CreateFence();
    public IGpuTimestampPool CreateTimestampPool(uint capacity) => inner.Factory.CreateTimestampPool(capacity);
}
