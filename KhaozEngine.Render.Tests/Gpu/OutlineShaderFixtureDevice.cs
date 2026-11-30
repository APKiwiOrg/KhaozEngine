using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Gpu;

namespace KhaozEngine.Tests.Gpu;

internal sealed class OutlineShaderFixtureDevice(IGpuDevice device, bool bundled) : IGpuDevice, IGpuResourceFactory
{
    readonly Dictionary<IGpuShaderSet, OutlineShaderFixtures.Route> _compiledSets = [];
    readonly HashSet<(string Id, string Variant)> _compiledPipelines = [];

    internal IReadOnlySet<(string Id, string Variant)> CompiledPipelines => _compiledPipelines;
    internal IGpuTexture? VisibleDepth { get; private set; }
    public GpuBackendKind Backend => device.Backend;
    public GpuCapabilities Capabilities => device.Capabilities;
    public GpuDeviceDiagnostics Diagnostics => device.Diagnostics;
    public IGpuResourceFactory Factory => this;
    public IGpuFramebuffer? SwapchainFramebuffer => device.SwapchainFramebuffer;
    public IGpuSampler PointSampler => device.PointSampler;
    public IGpuSampler LinearSampler => device.LinearSampler;
    public bool SyncToVerticalBlank { get => device.SyncToVerticalBlank; set => device.SyncToVerticalBlank = value; }
    public void Submit(IGpuCommandList cl) => device.Submit(cl);
    public void Submit(IGpuCommandList cl, IGpuFence fence) => device.Submit(cl, fence);
    public void Submit(IGpuCommandList cl, ReadOnlySpan<IGpuFence> fences) => device.Submit(cl, fences);
    public void WaitForIdle() => device.WaitForIdle();
    public void UpdateBuffer<T>(IGpuBuffer b, uint offset, ReadOnlySpan<T> data) where T : unmanaged =>
        device.UpdateBuffer(b, offset, data);
    public void UpdateBuffer<T>(IGpuBuffer b, uint offset, T[] data) where T : unmanaged =>
        device.UpdateBuffer(b, offset, data);
    public void UpdateBuffer<T>(IGpuBuffer b, uint offset, in T data) where T : unmanaged =>
        device.UpdateBuffer(b, offset, data);
    public void UpdateTexture(IGpuTexture t, byte[] data, uint x, uint y, uint w, uint h) =>
        device.UpdateTexture(t, data, x, y, w, h);
    public void UpdateTexture(IGpuTexture t, byte[] data, uint x, uint y, uint w, uint h, uint mip, uint layer) =>
        device.UpdateTexture(t, data, x, y, w, h, mip, layer);
    public MappedData Map(IGpuTexture t, GpuMapMode mode) => device.Map(t, mode);
    public MappedData Map(IGpuBuffer b, GpuMapMode mode) => device.Map(b, mode);
    public void Unmap(IGpuTexture t) => device.Unmap(t);
    public void Unmap(IGpuBuffer b) => device.Unmap(b);
    public void ResizeSwapchain(uint w, uint h) => device.ResizeSwapchain(w, h);
    public void Present() => device.Present();
    public void Dispose() { }

    public IGpuBuffer CreateBuffer(in GpuBufferDescription d) => device.Factory.CreateBuffer(d);
    public IGpuTexture CreateTexture(in GpuTextureDescription d) => device.Factory.CreateTexture(d);
    public IGpuFramebuffer CreateFramebuffer(IGpuTexture? depth, params IGpuTexture[] colour) =>
        device.Factory.CreateFramebuffer(depth, colour);
    public IGpuSampler CreateSampler(in GpuSamplerDescription d) => device.Factory.CreateSampler(d);
    public IGpuResourceLayout CreateResourceLayout(in GpuResourceLayoutDescription d) => device.Factory.CreateResourceLayout(d);
    public IGpuResourceSet CreateResourceSet(in GpuResourceSetDescription d)
    {
        if (d.Resources is [IGpuTexture { Format: GpuPixelFormat.R8UNorm },
            IGpuTexture { Format: GpuPixelFormat.R16G16Float }, IGpuTexture { Format: GpuPixelFormat.R32Float } visibleDepth,
            IGpuTexture, IGpuSampler, IGpuSampler, IGpuBuffer])
            VisibleDepth = visibleDepth;
        return device.Factory.CreateResourceSet(d);
    }

    public IGpuShaderSet CreateShadersFromSpirv(string vertex, string fragment)
    {
        var route = bundled
            ? OutlineShaderFixtures.Routes.SingleOrDefault(route => route.Vertex == vertex && route.Fragment == fragment)
            : null;
        if (route is null) return device.Factory.CreateShadersFromSpirv(vertex, fragment);
        var set = device.Factory.CreateShaders(OutlineShaderFixtures.Bundle.Get(route.Id, route.Variant));
        _compiledSets.Add(set, route);
        return set;
    }

    public IGpuShaderSet CreateShaders(GpuShaderProgram program) => device.Factory.CreateShaders(program);
    public IGpuComputeShader CreateComputeShaderFromSpirv(string source) => device.Factory.CreateComputeShaderFromSpirv(source);
    public IGpuPipeline CreateGraphicsPipeline(in GpuPipelineDescription d)
    {
        var pipeline = device.Factory.CreateGraphicsPipeline(d);
        if (_compiledSets.TryGetValue(d.ShaderSet, out var route))
            _compiledPipelines.Add((route.Id, route.Variant));
        return pipeline;
    }

    public IGpuComputePipeline CreateComputePipeline(in GpuComputePipelineDescription d) => device.Factory.CreateComputePipeline(d);
    public IGpuCommandList CreateCommandList() => device.Factory.CreateCommandList();
    public IGpuFence CreateFence() => device.Factory.CreateFence();
}
