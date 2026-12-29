using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;

namespace KhaozEngine.Tests.Gpu
{
    /// <summary>A pass-through <see cref="IGpuCommandList"/> that records every <c>UpdateBuffer</c>, every
    /// <c>ResolveTexture</c> and every texture COPY a pass records, so a test can assert on the SHAPE of a frame
    /// (how many uploads, to which buffer, covering what extent, which multisampled source lands in which
    /// single-sample destination, and which copy overload named which subresources) rather than on pixels.
    /// Everything else forwards untouched, so the frame renders exactly as it would have.
    /// <para>Give <see cref="Inner"/> to <c>IGpuDevice.Submit</c>: the device needs the real list, not this.</para>
    /// <para>The READ half (which uniform windows each draw bound) is opt-in and lives in
    /// <c>RecordingGpuCommandList.Reads.cs</c>: set <see cref="UniformWindowsOfSet"/> before recording and the
    /// draws stamp <see cref="Reads"/>, which is what turns a write timeline into an answer about what any draw
    /// could actually have observed.</para>
    /// <para>
    /// THE RESOLVE HALF IS DEVICE-FREE ON PURPOSE. Wrapped around a <see cref="NullGpuCommandList"/> over a
    /// <see cref="FakeGpuDevice"/> it answers "which resolves did this pass ask for", which is the wiring half of
    /// <see href="https://github.com/APKiwiOrg/KhaozEngine/issues/603">#603</see>: a resolve deleted or pointed at
    /// the wrong texture is a source-code fault that no GPU is needed to see, and catching it on the ordinary
    /// push-path suite is far cheaper than waiting for a leg with a device.
    /// </para></summary>
    internal sealed partial class RecordingGpuCommandList : IGpuCommandList
    {
        /// <summary>One recorded upload: which buffer, at what byte offset, how many bytes, (only when
        /// <see cref="CapturePayloads"/> is on) the bytes themselves, and how many draws or dispatches had already
        /// been recorded when it went in. That last number is what turns a pair of uploads into an ORDERING fact:
        /// two writes to one range with no draw between them are a redundant write, and two with a draw between
        /// them are the ring-collapse hazard <c>UniformRewriteAudit</c> looks for (#483).</summary>
        internal readonly record struct Upload(IGpuBuffer Buffer, uint Offset, uint Bytes, byte[]? Data = null,
            int DrawsBefore = 0, int FramebufferBindsBefore = 0)
        {
            /// <summary>Whether this write covers the destination from offset 0 to its end. That is the only shape
            /// Veldrid's D3D11 backend sent down the cheap <c>UpdateSubresource</c> path for a uniform buffer;
            /// anything narrower is a staging round trip that Maps the immediate context and waits on the GPU.</summary>
            public bool IsWholeBuffer => Offset == 0 && Bytes == Buffer.SizeInBytes;
        }

        /// <summary>One recorded multisample resolve: which texture was averaged into which.</summary>
        internal readonly record struct Resolve(IGpuTexture Source, IGpuTexture Destination, bool PreserveSource = false);

        /// <summary>One <see cref="ClearColorTarget"/>: the attachment index and the colour it was cleared to.</summary>
        internal readonly record struct ColourClear(uint Index, Color Rgba);

        /// <summary>One recorded texture copy, and WHICH FORM of it. <see cref="WholeResource"/> is the
        /// <c>CopyTexture</c> overload, which names every mip level and array layer on both sides and so demands
        /// the two textures agree on shape (the native Metal and Vulkan backends refuse a mismatch outright, and
        /// Direct3D 11's <c>CopyResource</c> wants two identical descriptions). Everything else is a
        /// <c>CopyTextureSubresource</c>, which names one level and layer per side and validates only the extent.
        /// A caller copying a MIPPED source into a single-mip destination must use the second form, which is what
        /// <see href="https://github.com/APKiwiOrg/KhaozEngine/issues/21">#21</see> was.</summary>
        internal readonly record struct TextureCopy(IGpuTexture Source, IGpuTexture Destination, bool WholeResource,
            uint SourceMipLevel, uint SourceArrayLayer, uint DestinationMipLevel, uint DestinationArrayLayer,
            uint Width, uint Height);

        readonly List<Upload> _uploads = new();
        readonly List<Resolve> _resolves = new();
        readonly List<TextureCopy> _textureCopies = new();
        readonly List<ColourClear> _colourClears = new();
        int _draws;
        int _framebufferBinds;

        /// <summary>Framebuffer binds recorded since the last <see cref="Clear"/>. Paired with
        /// <see cref="Upload.FramebufferBindsBefore"/> it tells a test whether an upload landed before the pass
        /// opened, which is what keeps a staging backend from ending and reopening the pass for it.</summary>
        public int FramebufferBinds => _framebufferBinds;

        public RecordingGpuCommandList(IGpuCommandList inner) => Inner = inner;
        internal bool ForceAttachmentStores { get; init; }
        internal List<(IGpuFramebuffer Framebuffer, GpuAttachmentStoreActions Stores)> AttachmentStoreBindings { get; } = [];
        public void SetFramebufferWithStoreActions(IGpuFramebuffer fb, in GpuAttachmentStoreActions stores)
        {
            AttachmentStoreBindings.Add((fb, ForceAttachmentStores ? default : stores));
            if (ForceAttachmentStores) SetFramebuffer(fb);
            else
            {
                NoteFramebuffer(fb);
                Inner.SetFramebufferWithStoreActions(fb, stores);
            }
        }

        /// <summary>Keep a COPY of each upload's bytes in <see cref="Upload.Data"/>, so a test can assert what a
        /// packed CPU image actually holds and not only its extent. Off by default: a real frame's list carries
        /// megabytes of vertex data a shape assertion never reads, and copying it would make every
        /// <c>[GpuFact]</c> here pay for the one thing only the device-free mirror tests want.</summary>
        public bool CapturePayloads { get; set; }
        internal Predicate<IGpuBuffer>? CapturePayloadFor { get; init; }

        bool ShouldCapturePayload(IGpuBuffer buffer) => CapturePayloads || CapturePayloadFor?.Invoke(buffer) == true;

        /// <summary>The wrapped list. Submit THIS to the device.</summary>
        public IGpuCommandList Inner { get; }

        /// <summary>Uploads recorded since the last <see cref="Clear"/>, in the order they were recorded.</summary>
        public IReadOnlyList<Upload> Uploads => _uploads;

        /// <summary>Colour-target clears recorded since the last <see cref="Clear"/>, in order.</summary>
        public IReadOnlyList<ColourClear> ColourClears => _colourClears;

        /// <summary>Resolves recorded since the last <see cref="Clear"/>, IN THE ORDER THEY WERE RECORDED. The
        /// order is part of what a test asserts: a resolve issued before the pass that writes its source publishes
        /// the previous frame, which is a defect the destination's contents show and a count never would.</summary>
        public IReadOnlyList<Resolve> Resolves => _resolves;

        /// <summary>Texture copies recorded since the last <see cref="Clear"/>, in the order they were recorded,
        /// each carrying which overload issued it.</summary>
        public IReadOnlyList<TextureCopy> TextureCopies => _textureCopies;

        /// <summary>Forget everything recorded so far (call between frames to assert on ONE frame).</summary>
        public void Clear()
        {
            _uploads.Clear();
            _resolves.Clear();
            _textureCopies.Clear();
            _colourClears.Clear();
            _colourClearTargets.Clear();
            ClearDraws();
            _draws = 0;
            _framebufferBinds = 0;
            FramebufferBindings.Clear();
            ClearReads();
        }

        /// <summary>Draws and dispatches recorded since the last <see cref="Clear"/>. A dispatch counts because a
        /// compute pass reads a uniform buffer exactly as a draw does, and the ocean's FFT is the engine's one
        /// record-time uniform write feeding one.</summary>
        public int DrawCount => _draws;

        /// <summary>Every recorded upload whose destination is <paramref name="sizeInBytes"/> bytes.</summary>
        public List<Upload> ToBuffersOfSize(uint sizeInBytes)
        {
            var hits = new List<Upload>();
            foreach (Upload u in _uploads) if (u.Buffer.SizeInBytes == sizeInBytes) hits.Add(u);
            return hits;
        }

        public void UpdateBuffer<T>(IGpuBuffer b, uint offsetBytes, in T data) where T : unmanaged
        {
            _uploads.Add(new Upload(b, offsetBytes, (uint)Unsafe.SizeOf<T>(),
                ShouldCapturePayload(b) ? MemoryMarshal.AsBytes(new ReadOnlySpan<T>(in data)).ToArray() : null, _draws,
                _framebufferBinds));
            Inner.UpdateBuffer(b, offsetBytes, in data);
        }

        /// <summary>Edits a copy of each span upload before it is recorded and forwarded.</summary>
        internal Action<IGpuBuffer, byte[]>? MapUpload { get; init; }

        public void UpdateBuffer<T>(IGpuBuffer b, uint offsetBytes, ReadOnlySpan<T> data) where T : unmanaged
        {
            if (MapUpload is { } map)
            {
                byte[] mapped = MemoryMarshal.AsBytes(data).ToArray();
                map(b, mapped);
                data = MemoryMarshal.Cast<byte, T>(mapped);
            }
            _uploads.Add(new Upload(b, offsetBytes, (uint)(data.Length * Unsafe.SizeOf<T>()),
                ShouldCapturePayload(b) ? MemoryMarshal.AsBytes(data).ToArray() : null, _draws, _framebufferBinds));
            Inner.UpdateBuffer(b, offsetBytes, data);
        }

        public void Begin() => Inner.Begin();
        public void End() => Inner.End();
        public void SetFramebuffer(IGpuFramebuffer fb)
        {
            NoteFramebuffer(fb);
            Inner.SetFramebuffer(fb);
        }
        internal Func<IGpuFramebuffer, uint, Color, Color>? MapColorClear { get; init; }

        public void ClearColorTarget(uint index, Color rgba)
        {
            if (MapColorClear is { } map && FramebufferBindings.Count > 0)
                rgba = map(FramebufferBindings[^1], index, rgba);
            _colourClears.Add(new ColourClear(index, rgba));
            _colourClearTargets.Add(FramebufferBindings.Count > 0 ? FramebufferBindings[^1] : null);
            Inner.ClearColorTarget(index, rgba);
        }
        public void ClearDepthStencil(float depth) => Inner.ClearDepthStencil(depth);
        public void SetPipeline(IGpuPipeline p) { TraceCommand("pipeline", p); NotePipeline(p); Inner.SetPipeline(p); }
        public void SetGraphicsResourceSet(uint slot, IGpuResourceSet set)
        {
            TraceCommand("bind", _currentPipeline, slot);
            NoteGraphicsSet(slot, set, 0);
            Inner.SetGraphicsResourceSet(slot, set);
        }
        public void SetGraphicsResourceSet(uint slot, IGpuResourceSet set, uint dynamicOffset)
        {
            TraceCommand("bind", _currentPipeline, slot, dynamicOffset);
            NoteGraphicsSet(slot, set, dynamicOffset);
            Inner.SetGraphicsResourceSet(slot, set, dynamicOffset);
        }
        public void SetVertexBuffer(uint slot, IGpuBuffer b) { NoteVertexBuffer(slot, b); Inner.SetVertexBuffer(slot, b); }
        public void SetVertexBuffer(uint slot, IGpuBuffer b, uint offsetBytes) { NoteVertexBuffer(slot, b); Inner.SetVertexBuffer(slot, b, offsetBytes); }
        public void SetIndexBuffer(IGpuBuffer b, GpuIndexFormat fmt) { NoteIndexBuffer(b); Inner.SetIndexBuffer(b, fmt); }
        public void SetScissorRect(uint index, uint x, uint y, uint w, uint h)
        {
            TraceCommand("scissor", _currentPipeline, x, w);
            Inner.SetScissorRect(index, x, y, w, h);
        }
        public void SetFullScissorRects()
        {
            TraceCommand("full-scissor", _currentPipeline);
            Inner.SetFullScissorRects();
        }
        public void Draw(uint vertexCount, uint instanceCount, uint vertexStart, uint instanceStart)
        {
            TraceCommand("draw", _currentPipeline, instanceStart, instanceCount);
            NoteDrawStep();
            NoteGraphicsReads();
            if (CaptureInstancedBindings) NoteDrawBindings(vertexCount, vertexStart);
            _draws++;
            Inner.Draw(vertexCount, instanceCount, vertexStart, instanceStart);
        }
        public void Draw(uint vertexCount)
        {
            TraceCommand("draw", _currentPipeline, 0, 1);
            NoteDrawStep();
            NoteGraphicsReads();
            _draws++;
            Inner.Draw(vertexCount);
        }
        public void DrawIndexed(uint indexCount, uint instanceCount, uint indexStart, int vertexOffset, uint instanceStart)
        {
            TraceCommand("draw", _currentPipeline, instanceStart, instanceCount);
            NoteDrawStep();
            NoteGraphicsReads();
            NoteIndexedDraw(indexCount, indexStart, vertexOffset, instanceCount, instanceStart);
            _draws++;
            Inner.DrawIndexed(indexCount, instanceCount, indexStart, vertexOffset, instanceStart);
        }
        public void CopyBuffer(IGpuBuffer src, uint srcOffsetBytes, IGpuBuffer dst, uint dstOffsetBytes, uint sizeInBytes)
            => Inner.CopyBuffer(src, srcOffsetBytes, dst, dstOffsetBytes, sizeInBytes);
        public void CopyTexture(IGpuTexture src, IGpuTexture dst)
        {
            _textureCopies.Add(new TextureCopy(src, dst, true, 0, 0, 0, 0, src.Width, src.Height));
            NoteCopyStep(dst);
            Inner.CopyTexture(src, dst);
        }
        public void CopyTextureSubresource(IGpuTexture src, uint srcMipLevel, uint srcArrayLayer, IGpuTexture dst, uint width, uint height)
        {
            _textureCopies.Add(new TextureCopy(src, dst, false, srcMipLevel, srcArrayLayer, 0, 0, width, height));
            Inner.CopyTextureSubresource(src, srcMipLevel, srcArrayLayer, dst, width, height);
        }
        public void CopyTextureSubresource(IGpuTexture src, uint srcMipLevel, uint srcArrayLayer,
            IGpuTexture dst, uint dstMipLevel, uint dstArrayLayer, uint width, uint height)
        {
            _textureCopies.Add(new TextureCopy(src, dst, false, srcMipLevel, srcArrayLayer, dstMipLevel,
                dstArrayLayer, width, height));
            Inner.CopyTextureSubresource(src, srcMipLevel, srcArrayLayer, dst, dstMipLevel, dstArrayLayer, width, height);
        }
        public void GenerateMipmaps(IGpuTexture texture) => Inner.GenerateMipmaps(texture);
        public void ResolveTexture(IGpuTexture src, IGpuTexture dst)
        {
            _resolves.Add(new Resolve(src, dst));
            Inner.ResolveTexture(src, dst);
        }
        public void ResolveTexture(IGpuTexture src, IGpuTexture dst, bool preserveSource)
        {
            _resolves.Add(new Resolve(src, dst, preserveSource));
            Inner.ResolveTexture(src, dst, preserveSource);
        }
        public void SetComputePipeline(IGpuComputePipeline p) { _currentComputePipeline = p; Inner.SetComputePipeline(p); }
        public void SetComputeResourceSet(uint slot, IGpuResourceSet set)
        {
            NoteComputeSet(slot, set, 0);
            Inner.SetComputeResourceSet(slot, set);
        }
        public void SetComputeResourceSet(uint slot, IGpuResourceSet set, uint dynamicOffset)
        {
            NoteComputeSet(slot, set, dynamicOffset);
            Inner.SetComputeResourceSet(slot, set, dynamicOffset);
        }
        public void Dispatch(uint groupCountX, uint groupCountY, uint groupCountZ)
        {
            NoteComputeReads();
            NoteComputeDispatch();
            _draws++;
            Inner.Dispatch(groupCountX, groupCountY, groupCountZ);
        }
        public void Dispose() => Inner.Dispose();
    }
}
