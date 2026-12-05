using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Gpu;

namespace KhaozEngine.Tests.Gpu;

internal sealed class OutlineShaderFixtureDevice(IGpuDevice device, bool useProduction) : IGpuDevice, IGpuResourceFactory
{
    static readonly Lazy<GpuShaderBundle> ComparatorBundle = new(() =>
        GpuShaderBundle.FromAssembly(typeof(OutlineShaderFixtureDevice).Assembly));

    readonly Dictionary<IGpuShaderSet, (string Id, string Variant)> _shaderSets = [];
    readonly Dictionary<IGpuPipeline, (string Id, string Variant)> _pipelinePrograms = [];

    internal IEnumerable<(IGpuFramebuffer Target, (string Id, string Variant) Program)> DrawPrograms(
        IEnumerable<RecordingGpuCommandList.Step> steps)
        => steps.Where(step => step.CopyDestination is null).Select(step =>
            (step.Framebuffer ?? throw new InvalidOperationException("An outline draw has no framebuffer."),
             _pipelinePrograms[step.Pipeline ?? throw new InvalidOperationException("An outline draw has no pipeline.")]));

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

    public IGpuShaderSet CreateShadersFromSpirv(string vertex, string fragment) =>
        device.Factory.CreateShadersFromSpirv(vertex, fragment);

    public IGpuShaderSet CreateShaders(GpuShaderProgram program)
    {
        if (!program.Id.StartsWith("outline.", StringComparison.Ordinal)) return device.Factory.CreateShaders(program);
        Xunit.Assert.Same(Render3DShaderBundle.Get(program.Id, program.Variant), program);
        var selected = useProduction ? program
            : ComparatorBundle.Value.Get($"landing12Graphics.{program.Id.Replace('.', '-')}", program.Variant);
        var set = ObservedGraphicsShaderSet.Create(device.Factory, selected, out var key);
        _shaderSets.Add(set, key);
        return set;
    }

    public IGpuComputeShader CreateComputeShaderFromSpirv(string source) => device.Factory.CreateComputeShaderFromSpirv(source);
    public IGpuPipeline CreateGraphicsPipeline(in GpuPipelineDescription d)
    {
        var pipeline = device.Factory.CreateGraphicsPipeline(d);
        if (_shaderSets.TryGetValue(d.ShaderSet, out var key))
            _pipelinePrograms.Add(pipeline, key);
        return pipeline;
    }

    public IGpuComputePipeline CreateComputePipeline(in GpuComputePipelineDescription d) => device.Factory.CreateComputePipeline(d);
    public IGpuCommandList CreateCommandList() => device.Factory.CreateCommandList();
    public IGpuFence CreateFence() => device.Factory.CreateFence();
}
