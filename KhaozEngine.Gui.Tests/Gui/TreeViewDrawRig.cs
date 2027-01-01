using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using KhaozEngine.Gpu;
using KhaozEngine.Gui;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D;

namespace KhaozEngine.Tests.Gui;

// Inert resource handles let the real batch record rows without a device or pixel readback.
internal sealed class TreeViewDrawRig : IDisposable
{
    readonly Device _device = new();
    internal SpriteBatch Batch { get; }
    internal Texture2D White { get; }
    internal SpriteFont Font { get; }
    internal Commands CommandList { get; } = new();
    internal bool RefuseTextureUpload { set => _device.RefuseTextureUpload = value; }
    internal Action<Texture, GpuTextureRegion, byte[]>? TextureUpload { set => _device.TextureUpload = value; }

    internal TreeViewDrawRig()
    {
        Batch = new SpriteBatch(_device, new GpuOutputDescription(null, GpuPixelFormat.R8G8B8A8UNorm));
        White = Texture2D.Wrap(new Texture(1, 1), 1, 1);
        Font = SpriteFont.Build(_device, DefaultFont.Bytes, 16f);
    }

    internal Texture2D Picture(uint width, uint height) => Texture2D.Wrap(new Texture(width, height), (int)width, (int)height);

    internal void Draw(TreeView tree, Rect? outerClip = null)
    {
        Batch.NewFrame(CommandList, 400, 300);
        Batch.Begin();
        if (outerClip is { } clip) Batch.SetScissor(clip);
        tree.Draw(Batch, White, Font);
        if (outerClip is not null) Batch.ClearScissor();
        Batch.End();
    }

    public void Dispose()
    {
        Font.Dispose();
        White.Dispose();
        Batch.Dispose();
        _device.Dispose();
    }

    internal sealed class Device : IGpuDevice, INativeGpuToken
    {
        public ulong NativeToken => 1;
        public GpuBackendKind Backend => GpuBackendKind.Vulkan;
        public GpuCapabilities Capabilities { get; } = new(false, true, "Row recorder",
            samplerAnisotropy: false, samplerLodBias: false, maxMsaaSampleCount: 1,
            supportsCompute: false, supportsCompletionFences: false);
        public IGpuResourceFactory Factory { get; } = new Factory();
        public IGpuFramebuffer? SwapchainFramebuffer => null;
        public IGpuSampler PointSampler { get; } = new Sampler("point");
        public IGpuSampler LinearSampler { get; } = new Sampler("linear");
        public bool SyncToVerticalBlank { get; set; }
        internal bool RefuseTextureUpload { get; set; }
        internal Action<Texture, GpuTextureRegion, byte[]>? TextureUpload { get; set; }
        public void Submit(IGpuCommandList cl) { }
        public void Submit(IGpuCommandList cl, IGpuFence fence) => throw new NotSupportedException();
        public void WaitForIdle() { }
        public void UpdateBuffer<T>(IGpuBuffer b, uint offsetBytes, ReadOnlySpan<T> data) where T : unmanaged =>
            ((Buffer)b).Write(offsetBytes, data);
        public void UpdateBuffer<T>(IGpuBuffer b, uint offsetBytes, T[] data) where T : unmanaged =>
            ((Buffer)b).Write(offsetBytes, (ReadOnlySpan<T>)data);
        public void UpdateBuffer<T>(IGpuBuffer b, uint offsetBytes, in T data) where T : unmanaged =>
            ((Buffer)b).Write(offsetBytes, new ReadOnlySpan<T>(in data));
        public void UpdateTexture(IGpuTexture texture, byte[] data, uint x, uint y, uint width, uint height)
        {
            if (RefuseTextureUpload) throw new InvalidOperationException("The test device refused this upload.");
            TextureUpload?.Invoke((Texture)texture, new(x, y, width, height), data);
        }
        public void UpdateTexture(IGpuTexture texture, byte[] data, uint x, uint y, uint width, uint height,
            uint mipLevel, uint arrayLayer)
        { }
        public MappedData Map(IGpuTexture staging, GpuMapMode mode) => throw new NotSupportedException();
        public void Unmap(IGpuTexture staging) { }
        public MappedData Map(IGpuBuffer staging, GpuMapMode mode) => throw new NotSupportedException();
        public void Unmap(IGpuBuffer staging) { }
        public void ResizeSwapchain(uint w, uint h) { }
        public void Present() { }
        public void Dispose() { }
    }

    sealed class Factory : IGpuResourceFactory
    {
        public IGpuBuffer CreateBuffer(in GpuBufferDescription d) => new Buffer(d.SizeInBytes);
        public IGpuTexture CreateTexture(in GpuTextureDescription d) => new Texture(d.Width, d.Height) { Description = d };
        public IGpuFramebuffer CreateFramebuffer(IGpuTexture? depth, params IGpuTexture[] colour) =>
            throw new NotSupportedException();
        public IGpuSampler CreateSampler(in GpuSamplerDescription d) => new Handle();
        public IGpuResourceLayout CreateResourceLayout(in GpuResourceLayoutDescription d) => new Handle();
        public IGpuResourceSet CreateResourceSet(in GpuResourceSetDescription d) => new ResourceSet(d.Resources);
        public IGpuShaderSet CreateShaders(GpuShaderProgram program) => new Handle();
        public IGpuPipeline CreateGraphicsPipeline(in GpuPipelineDescription d) => new Pipeline(d.BlendAttachments[0]);
        public IGpuCommandList CreateCommandList() => new Commands();
        public IGpuComputePipeline CreateComputePipeline(in GpuComputePipelineDescription d) => throw new NotSupportedException();
        public IGpuFence CreateFence() => throw new NotSupportedException();
    }

    internal sealed class Buffer(uint size) : IGpuBuffer
    {
        private readonly byte[] _bytes = new byte[size];
        public uint SizeInBytes => size;
        internal void Write<T>(uint offset, ReadOnlySpan<T> data) where T : unmanaged =>
            MemoryMarshal.AsBytes(data).CopyTo(_bytes.AsSpan((int)offset));
        internal ReadOnlySpan<float> Floats(uint offset, int count) =>
            MemoryMarshal.Cast<byte, float>(_bytes.AsSpan((int)offset, count * sizeof(float)));
        public void Dispose() { }
    }

    internal sealed class Texture(uint width, uint height) : IGpuTexture, INativeGpuToken
    {
        private static long _tokens;
        public ulong NativeToken { get; } = (ulong)Interlocked.Increment(ref _tokens);
        public uint Width => width;
        public uint Height => height;
        public uint MipLevels => 1;
        public uint SampleCount => 1;
        public GpuPixelFormat Format => GpuPixelFormat.R8G8B8A8UNorm;
        internal GpuTextureDescription Description { get; init; }
        internal bool IsDisposed { get; private set; }
        public void Dispose() => IsDisposed = true;
    }

    sealed class Handle : IGpuSampler, IGpuResourceLayout, IGpuShaderSet
    {
        public void Dispose() { }
    }

    internal sealed class Sampler(string name) : IGpuSampler
    {
        internal string Name { get; } = name;
        public void Dispose() { }
    }

    internal sealed class ResourceSet(IGpuBindableResource[] resources) : IGpuResourceSet
    {
        internal IGpuBindableResource[] Resources { get; } = resources;
        public void Dispose() { }
    }

    internal sealed class Pipeline(GpuBlendAttachment blend) : IGpuPipeline
    {
        internal GpuBlendAttachment Blend { get; } = blend;
        public void Dispose() { }
    }

    internal readonly record struct GpuTextureRegion(uint X, uint Y, uint Width, uint Height);

    /// <summary>What was bound when the batch asked for its triangles.</summary>
    internal readonly record struct SpriteCall(Pipeline Pipeline, ResourceSet Textures, ResourceSet Projection, uint ProjectionOffset,
        Buffer Vertices, uint Start, uint Count, uint Instances, Rect? Clip);

    internal sealed record Framebuffer(uint Width, uint Height) : IGpuFramebuffer, INativeGpuToken
    {
        public GpuOutputDescription Outputs { get; } = new(null, GpuPixelFormat.R8G8B8A8UNorm);
        public ulong NativeToken => 1;
        public void Dispose() { }
    }

    internal sealed class Commands : IGpuCommandList, IGpuCommandListNativeRecording, INativeGpuToken
    {
        public ulong NativeToken => 1;
        public IGpuFramebuffer? FramebufferForNativeRecording { get; private set; }
        public void AfterNativeRecording() { }
        internal Action<SpriteCall>? SpriteDraw { get; set; }
        internal List<Rect> Scissors { get; } = new();
        private SpriteCall _bound;
        public void Begin() => _bound = default;
        public void End() { }
        public void SetFramebuffer(IGpuFramebuffer fb) => FramebufferForNativeRecording = fb;
        public void ClearColorTarget(uint index, Color rgba) { }
        public void ClearDepthStencil(float depth) { }
        public void SetPipeline(IGpuPipeline p) => _bound = _bound with { Pipeline = (Pipeline)p };
        public void SetGraphicsResourceSet(uint slot, IGpuResourceSet set) => _bound = _bound with { Textures = (ResourceSet)set };
        public void SetGraphicsResourceSet(uint slot, IGpuResourceSet set, uint dynamicOffset) =>
            _bound = _bound with { Projection = (ResourceSet)set, ProjectionOffset = dynamicOffset };
        public void SetVertexBuffer(uint slot, IGpuBuffer b) => _bound = _bound with { Vertices = (Buffer)b };
        public void SetVertexBuffer(uint slot, IGpuBuffer b, uint offsetBytes) { }
        public void SetIndexBuffer(IGpuBuffer b, GpuIndexFormat fmt) { }
        public void SetScissorRect(uint index, uint x, uint y, uint w, uint h)
        {
            Scissors.Add(new Rect(x, y, w, h));
            _bound = _bound with { Clip = new Rect(x, y, w, h) };
        }
        public void SetFullScissorRects() => _bound = _bound with { Clip = null };
        public void Draw(uint vertexCount, uint instanceCount, uint vertexStart, uint instanceStart) =>
            SpriteDraw?.Invoke(_bound with { Start = vertexStart, Count = vertexCount, Instances = instanceCount });
        public void Draw(uint vertexCount) { }
        public void DrawIndexed(uint indexCount, uint instanceCount, uint indexStart, int vertexOffset, uint instanceStart) { }
        public void UpdateBuffer<T>(IGpuBuffer b, uint offsetBytes, in T data) where T : unmanaged =>
            ((Buffer)b).Write(offsetBytes, new ReadOnlySpan<T>(in data));
        public void UpdateBuffer<T>(IGpuBuffer b, uint offsetBytes, ReadOnlySpan<T> data) where T : unmanaged =>
            ((Buffer)b).Write(offsetBytes, data);
        public void CopyBuffer(IGpuBuffer src, uint srcOffsetBytes, IGpuBuffer dst, uint dstOffsetBytes, uint sizeInBytes) { }
        public void CopyTexture(IGpuTexture src, IGpuTexture dst) { }
        public void CopyTextureSubresource(IGpuTexture src, uint srcMipLevel, uint srcArrayLayer, IGpuTexture dst,
            uint width, uint height)
        { }
        public void CopyTextureSubresource(IGpuTexture src, uint srcMipLevel, uint srcArrayLayer, IGpuTexture dst,
            uint dstMipLevel, uint dstArrayLayer, uint width, uint height)
        { }
        public void GenerateMipmaps(IGpuTexture texture) { }
        public void ResolveTexture(IGpuTexture src, IGpuTexture dst) { }
        public void SetComputePipeline(IGpuComputePipeline p) { }
        public void SetComputeResourceSet(uint slot, IGpuResourceSet set) { }
        public void SetComputeResourceSet(uint slot, IGpuResourceSet set, uint dynamicOffset) { }
        public void Dispatch(uint groupCountX, uint groupCountY, uint groupCountZ) { }
        public void Dispose() { }
    }
}
