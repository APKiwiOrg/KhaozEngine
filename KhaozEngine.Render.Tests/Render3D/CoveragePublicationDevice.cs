using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Tests.Gpu;

namespace KhaozEngine.Tests.Render3D;

/// <summary>Scene-capable inert GPU boundary. Real Scene3D records commands, without claiming device output.</summary>
internal sealed class CoveragePublicationDevice : IGpuDevice, IGpuResourceFactory
{
    readonly FakeGpuDevice inner;
    readonly Dictionary<IGpuBuffer, byte[]> initialBuffers = [];
    internal ReadOnlySpan<byte> InitialBytes(IGpuBuffer buffer) => initialBuffers[buffer];
    internal string ComputeSource(IGpuComputePipeline pipeline) => ((ComputePipeline)(pipeline is CoverageDeferredComputePipeline deferred ? deferred.Inner : pipeline)).Source;
    readonly List<CoverageCarryTestDevice.Fence> fences = [];
    internal readonly List<(string Vertex, string Fragment, GpuShaderCompileOptions Options)> PrecisePrograms = [];
    internal bool AutoComplete = true, RefusePrecise, FailSubmission;
    internal Func<string, string, bool>? RefuseVertex;
    internal bool DeferCoverageCompilation;
    internal Func<string, string?, bool>? FailDeferredCompilation;
    internal Action? BeforeDeferredGraphicsJoin;
    internal readonly List<CoverageDeferredCompilation> DeferredPrograms = [];
    internal readonly List<FakeResourceLayout> Layouts = [];
    internal FakeGpuResourceFactory Resources => (FakeGpuResourceFactory)inner.Factory;
    internal CoveragePublicationDevice(bool compute = true, bool completion = true, int maxColorAttachments = 4)
        => inner = new(capabilityOverride: new GpuCapabilities(false, true, "coverage-publication",
            supportsCompute: compute, supportsCompletionFences: completion, supportsShadowMaps: true, maxMsaaSampleCount: 4)
            { MaxColorAttachments = maxColorAttachments });
    public GpuBackendKind Backend => inner.Backend;
    public GpuCapabilities Capabilities => inner.Capabilities;
    public IGpuResourceFactory Factory => this;
    public IGpuFramebuffer? SwapchainFramebuffer => null;
    public IGpuSampler PointSampler => inner.PointSampler;
    public IGpuSampler LinearSampler => inner.LinearSampler;
    public bool SyncToVerticalBlank { get; set; }
    public void Submit(IGpuCommandList commands) { if (FailSubmission) throw new InvalidOperationException(); }
    public void Submit(IGpuCommandList commands, IGpuFence completion) => Submit(commands, new[] { completion });
    public void Submit(IGpuCommandList commands, ReadOnlySpan<IGpuFence> completions)
    {
        Submit(commands);
        if (AutoComplete) foreach (var fence in completions) ((CoverageCarryTestDevice.Fence)fence).Complete = true;
    }
    public void WaitForIdle() { foreach (var fence in fences) fence.Complete = true; }
    public void UpdateBuffer<T>(IGpuBuffer b, uint o, ReadOnlySpan<T> data) where T : unmanaged
        => MemoryMarshal.AsBytes(data).CopyTo(initialBuffers[b].AsSpan(checked((int)o)));
    public void UpdateBuffer<T>(IGpuBuffer b, uint o, T[] data) where T : unmanaged => UpdateBuffer<T>(b, o, data.AsSpan());
    public void UpdateBuffer<T>(IGpuBuffer b, uint o, in T data) where T : unmanaged => UpdateBuffer(b, o, MemoryMarshal.CreateReadOnlySpan(in data, 1));
    public void UpdateTexture(IGpuTexture t, byte[] data, uint x, uint y, uint w, uint h) { }
    public void UpdateTexture(IGpuTexture t, byte[] data, uint x, uint y, uint w, uint h, uint m, uint l) { }
    public MappedData Map(IGpuTexture t, GpuMapMode mode) => throw new NotSupportedException();
    public void Unmap(IGpuTexture t) { }
    public MappedData Map(IGpuBuffer b, GpuMapMode mode) => throw new NotSupportedException();
    public void Unmap(IGpuBuffer b) { }
    public void ResizeSwapchain(uint w, uint h) { }
    public void Present() { }
    public void Dispose() => inner.Dispose();
    public IGpuBuffer CreateBuffer(in GpuBufferDescription d)
    {
        var buffer = Resources.CreateBuffer(d);
        initialBuffers.Add(buffer, new byte[d.SizeInBytes]); return buffer;
    }
    public IGpuTexture CreateTexture(in GpuTextureDescription d) => Resources.CreateTexture(d);
    public IGpuFramebuffer CreateFramebuffer(IGpuTexture? depth, params IGpuTexture[] color) => Resources.CreateFramebuffer(depth, color);
    public IGpuSampler CreateSampler(in GpuSamplerDescription d) => Resources.CreateSampler(d);
    public IGpuResourceLayout CreateResourceLayout(in GpuResourceLayoutDescription d)
    { var layout = (FakeResourceLayout)Resources.CreateResourceLayout(d); Layouts.Add(layout); return layout; }
    public IGpuResourceSet CreateResourceSet(in GpuResourceSetDescription d) => Resources.CreateResourceSet(d);
    public IGpuShaderSet CreateShadersFromSpirv(string vertex, string fragment) => Resources.CreateShadersFromSpirv(vertex, fragment);
    public IGpuShaderSet CreateShaders(GpuShaderProgram program) => Resources.CreateShaders(program);
    public IGpuShaderSet CreateShadersFromSpirv(string vertex, string fragment, GpuShaderCompileOptions options)
    {
        if (options.PreciseMath)
        {
            RequirePrecise(GpuShaderStages.Vertex);
            if (RefuseVertex?.Invoke(vertex, fragment) == true)
                throw new GpuShaderPolicyUnsupportedException(GpuShaderPolicyRefusal.PreciseMathUnavailable, GpuShaderStages.Vertex);
            PrecisePrograms.Add((vertex, fragment, options));
        }
        var shaders = CreateShadersFromSpirv(vertex, fragment);
        if (!DeferCoverageCompilation || !options.PreciseMath) return shaders;
        var deferred = new CoverageDeferredShaderSet(shaders, FailDeferredCompilation?.Invoke(vertex, fragment) == true,
            () => BeforeDeferredGraphicsJoin?.Invoke());
        DeferredPrograms.Add(deferred);
        return deferred;
    }
    public IGpuComputeShader CreateComputeShaderFromSpirv(string source) => new ComputeShader(source);
    public IGpuComputeShader CreateComputeShaderFromSpirv(string source, GpuShaderCompileOptions options)
    {
        if (options.PreciseMath) RequirePrecise(GpuShaderStages.Compute);
        var shader = new ComputeShader(source);
        if (!DeferCoverageCompilation || !options.PreciseMath) return shader;
        var deferred = new CoverageDeferredComputeShader(shader, FailDeferredCompilation?.Invoke(source, null) == true);
        DeferredPrograms.Add(deferred);
        return deferred;
    }
    void RequirePrecise(GpuShaderStages stage)
    { if (RefusePrecise) throw new GpuShaderPolicyUnsupportedException(GpuShaderPolicyRefusal.PreciseMathUnavailable, stage); }
    public IGpuPipeline CreateGraphicsPipeline(in GpuPipelineDescription d)
    {
        if (d.ShaderSet is not CoverageDeferredShaderSet deferred) return Resources.CreateGraphicsPipeline(d);
        var description = d;
        description.ShaderSet = deferred.Inner;
        return new CoverageDeferredGraphicsPipeline(Resources.CreateGraphicsPipeline(description), deferred);
    }
    public IGpuComputePipeline CreateComputePipeline(in GpuComputePipelineDescription d)
    {
        if (d.Shader is not CoverageDeferredComputeShader deferred) return new ComputePipeline(((ComputeShader)d.Shader).Source);
        return new CoverageDeferredComputePipeline(new ComputePipeline(((ComputeShader)deferred.Inner).Source), deferred);
    }
    public IGpuCommandList CreateCommandList() => new NullGpuCommandList();
    public IGpuFence CreateFence()
    { var fence = new CoverageCarryTestDevice.Fence(); fences.Add(fence); return fence; }
    sealed class ComputePipeline(string source) : IGpuComputePipeline
    { internal string Source { get; } = source; public void Dispose() { } }
    sealed class ComputeShader(string source) : IGpuComputeShader
    {
        internal string Source { get; } = source;
        public uint ThreadGroupSizeX => 64;
        public uint ThreadGroupSizeY => 1;
        public uint ThreadGroupSizeZ => 1;
        public void Dispose() { }
    }
}
