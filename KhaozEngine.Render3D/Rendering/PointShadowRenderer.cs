using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Render3D.Rendering
{
    /// <summary>
    /// The depth-only pass that fills either point-light shadow atlas: seven pipelines (three rigid casters,
    /// three skinned casters and the row clear), aligned face and caster slot rings, and scissor bookkeeping that
    /// keeps one cell's geometry inside one cell.
    /// <para>
    /// It is <see cref="ShadowMapRenderer"/> one geometry over, and deliberately so: same R32F single-colour target,
    /// same dynamic-offset face slots, same reuse of the model pass's already-uploaded instance buffer,
    /// same per-cell scissor standing in for a viewport the command-list seam does not have. What differs is the
    /// projection (a 90 degree face rather than a cascade ortho), the stored value (linear distance over radius
    /// rather than clip depth) and the clear (per row, by a quad).
    /// </para>
    /// </summary>
    /// <remarks>
    /// <para>
    /// NOTHING IS CULLED BY FACE WINDING HERE, which is the one place this pass deliberately departs from the
    /// cascade one. Two reasons, either sufficient. The face bases are mirrored (see <see cref="PointShadowMath"/>),
    /// so winding is reversed in this pass and a cull mode would mean the opposite of what it says. And the stored
    /// value wants the NEAREST surface: the receiver's compare is <c>distance &lt;= stored + bias</c>, so the front
    /// face is the one to keep, where the cascade pass keeps the far side as a bias trick a directional light can
    /// afford.
    /// </para>
    /// <para>
    /// THE UNIFORM SLOT RING IS THE SKINNED DEPTH RING'S, at <see cref="FaceSlotBytes"/> each, grown geometrically
    /// and uploaded whole from offset 0 (only a whole-buffer write escapes Direct3D 11's partial-uniform-write
    /// staging route, see the note on ModelRenderer's frame image). One slot per face, six faces per light, so a
    /// frame rendering three lights packs eighteen slots and uploads once.
    /// </para>
    /// </remarks>
    internal sealed partial class PointShadowRenderer : IDisposable
    {
        /// <summary>One 256-byte-aligned dynamic slot per (light, face). The payload is 176 bytes (a mat4, the
        /// light position and radius, the dissolve noise scale beside the render origin, the light's near radius,
        /// the two corners of its exclusion box and the interior cut). The slot is aligned for every backend and
        /// the Direct3D 11 friendly 16-constant multiple.</summary>
        internal const uint FaceSlotBytes = 256;

        readonly IGpuDevice _gd;
        readonly IGpuShaderSet _shaders;
        readonly IGpuShaderSet _dissolveShaders;
        readonly IGpuShaderSet _dissolveInvertedShaders;
        readonly IGpuShaderSet _clearShaders;
        readonly IGpuResourceLayout _layout;     // set 0: this face's matrix + light + noise (dynamic-offset UBO)
        readonly IGpuPipeline _pipeline;
        readonly IGpuPipeline _dissolvePipeline;
        readonly IGpuPipeline _dissolveInvertedPipeline;
        readonly IGpuPipeline _clearPipeline;

        IGpuBuffer _faceUbo;
        internal IGpuBuffer FaceUniformBuffer => _faceUbo;
        IGpuResourceSet _set;
        uint _faceSlots;
        byte[] _faceImage = Array.Empty<byte>();
        readonly GpuRetireQueue? _faceRetirement;
        FaceStorage? _layoutFaces;
        FaceStorage? _reservedFaces;
        FaceStorage? _pendingFaces;
        bool _firstLayoutWrite;
        internal int RefusedFaceRows { get; private set; }

        readonly record struct FaceStorage(IGpuBuffer Buffer, IGpuResourceSet Set, uint Slots, byte[] Image);
        // Grown-out slot buffers and their window sets. A prior frame's command list may still be reading one, so
        // they are retired rather than disposed inline, exactly as the instance buffer is.
        readonly List<IDisposable> _retired = new();

        public PointShadowRenderer(IGpuDevice gd, IGpuResourceLayout paletteLayout, GpuRetireQueue? faceRetirement = null)
        {
            ArgumentNullException.ThrowIfNull(gd);
            ArgumentNullException.ThrowIfNull(paletteLayout);
            _gd = gd;
            _paletteLayout = paletteLayout;
            _faceRetirement = faceRetirement;
            IGpuResourceFactory f = gd.Factory;
            using var construction = new ResourceConstruction();
            _shaders = construction.Own(f.CreateShaders(Render3DShaderBundle.Get("shadow.point")));
            _dissolveShaders = construction.Own(f.CreateShaders(Render3DShaderBundle.Get("shadow.point-dissolve")));
            _dissolveInvertedShaders = construction.Own(f.CreateShaders(Render3DShaderBundle.Get("shadow.point-dissolve-inverted")));
            _clearShaders = construction.Own(f.CreateShaders(Render3DShaderBundle.Get("shadow.point-clear")));

            _layout = construction.Own(f.CreateResourceLayout(new GpuResourceLayoutDescription(
                new GpuResourceLayoutElement("U", GpuResourceKind.UniformBuffer,
                    GpuShaderStages.Vertex | GpuShaderStages.Fragment, dynamic: true))));

            _interiorCutLayout = construction.Own(f.CreateResourceLayout(new GpuResourceLayoutDescription(
                new GpuResourceLayoutElement("InteriorCut", GpuResourceKind.TextureReadOnly, GpuShaderStages.Fragment),
                new GpuResourceLayoutElement("Samp", GpuResourceKind.Sampler, GpuShaderStages.Fragment))));
            _interiorCutBinding = construction.Own(new InteriorCutBinding(gd, _interiorCutLayout));

            GpuOutputDescription outputs = new(GpuPixelFormat.D32FloatS8UInt, GpuPixelFormat.R32Float);
            _pipeline = construction.Own(BuildCasterPipeline(f, outputs, _shaders, dissolve: false));
            _dissolvePipeline = construction.Own(BuildCasterPipeline(f, outputs, _dissolveShaders, dissolve: true));
            _dissolveInvertedPipeline = construction.Own(BuildCasterPipeline(f, outputs, _dissolveInvertedShaders, dissolve: true));
            _clearPipeline = construction.Own(BuildClearPipeline(f, outputs));
            InitializeSkinnedResources(f, outputs, construction);

            (_faceUbo, _set, _faceSlots) = AllocateSlots(PointShadowMath.FaceCount);
            construction.Own(_faceUbo);
            construction.Own(_set);
            _faceImage = new byte[checked((int)(_faceSlots * FaceSlotBytes))];
            construction.Commit();
        }

        // Begin precedes light submission. A base row can also need a transient row on the first write.
        internal void PrepareLayoutFaces(int baseRows)
        {
            _layoutFaces = CreateFaceStorage(checked((uint)baseRows * 2 * PointShadowMath.FaceCount));
            _firstLayoutWrite = true;
        }

        uint GrowthFor(int rows)
        {
            uint wanted = (uint)Math.Max(1, rows) * PointShadowMath.FaceCount;
            return wanted <= _faceSlots ? _faceSlots : Math.Max(wanted, _faceSlots * 2);
        }

        FaceStorage CreateFaceStorage(uint slots)
        {
            _retired.EnsureCapacity(_retired.Count + 4);
            var image = new byte[checked((int)(slots * FaceSlotBytes))];
            (IGpuBuffer buffer, IGpuResourceSet set, _) = AllocateSlots(slots);
            return new(buffer, set, slots, image);
        }

        internal bool TryReserveTransientFaces(int rows)
        {
            uint grown = GrowthFor(rows * 2);
            if (grown == _faceSlots || _reservedFaces?.Slots == grown) return true;
            try
            {
                _pendingFaces = CreateFaceStorage(grown);
                return true;
            }
            catch
            {
                return false;
            }
        }

        internal void CommitFaceLayout()
        {
            if (_pendingFaces is { } candidate)
            {
                RetireReservation();
                _reservedFaces = candidate;
                _pendingFaces = null;
            }
            _firstLayoutWrite = true;
            ClearFaceGrowthRefusal();
        }

        internal void DiscardPendingFaces()
        {
            if (_pendingFaces is not { } candidate) return;
            _pendingFaces = null;
            if (!ResourceConstruction.TryRelease(candidate.Set.Dispose)) _retired.Add(candidate.Set);
            if (!ResourceConstruction.TryRelease(candidate.Buffer.Dispose)) _retired.Add(candidate.Buffer);
        }

        void RetireReservation()
        {
            if (_reservedFaces is not { } unused) return;
            _reservedFaces = null;
            if (_faceRetirement is { } retirement)
                retirement.Retire(unused.Set, unused.Buffer, null);
            else
            {
                _retired.Add(unused.Buffer);
                _retired.Add(unused.Set);
            }
        }

        public void EnsureFaceCapacity(int slotsThisFrame)
        {
            uint grown = GrowthFor(slotsThisFrame);
            if (grown == _faceSlots) return;
            FaceStorage replacement;
            if (_reservedFaces is { } reserved && reserved.Slots == grown)
            {
                replacement = reserved;
                _reservedFaces = null;
            }
            else
            {
                try
                {
                    replacement = CreateFaceStorage(grown);
                }
                catch when (_firstLayoutWrite && _layoutFaces is { } prepared
                    && prepared.Slots >= (uint)slotsThisFrame * PointShadowMath.FaceCount)
                {
                    replacement = prepared;
                    _layoutFaces = null;
                }
                RetireReservation();
            }
            _retired.Add(_faceUbo);
            _retired.Add(_set);
            _faceImage.AsSpan().CopyTo(replacement.Image);
            (_faceUbo, _set, _faceSlots, _faceImage) =
                (replacement.Buffer, replacement.Set, replacement.Slots, replacement.Image);
        }

        internal bool TryEnsureFrameFaceCapacity(int rows, out bool newRefusal)
        {
            newRefusal = false;
            if (rows > 0 && RefusedFaceRows == rows) return false;
            try
            {
                EnsureFaceCapacity(rows);
            }
            catch
            {
                RefusedFaceRows = rows;
                newRefusal = true;
                return false;
            }
            RefusedFaceRows = 0;
            return true;
        }

        internal void CompleteLayoutWrite() => _firstLayoutWrite = false;
        internal void ClearFaceGrowthRefusal() => RefusedFaceRows = 0;

        /// <summary>Pack one face's slot: its clip-corrected world-to-cell matrix, the light in the SAME space the
        /// caster geometry is in (render space when a render origin is in force) with its radius, the dissolve
        /// noise scale beside this frame's render origin (which the dissolve variants add back to reach absolute
        /// world space), the light's near radius in metres, inside which the caster fragments discard rather
        /// than store (a light's own fixture), and the two corners of its exclusion box, which do the same job in
        /// the shape a wall-mounted fixture needs. The box corners are in the SAME render space the light position
        /// is in, because that is the space the fragments compare against, and an empty pair (low corner past high)
        /// is how a light with no box is packed. <paramref name="index"/> is the flat (light * 6 + face)
        /// slot.</summary>
        public void PackFace(int index, in Matrix4x4 faceViewProjRenderSpace, Vector3 lightPosRenderSpace,
            float radius, float noiseScale, Vector3 renderOrigin, float nearRadius,
            Vector3 exclusionMinRenderSpace, Vector3 exclusionMaxRenderSpace)
        {
            var lightPosRadius = new Vector4(lightPosRenderSpace, radius);
            var noise = new Vector4(noiseScale, renderOrigin.X, renderOrigin.Y, renderOrigin.Z);
            var near = new Vector4(MathF.Max(0f, nearRadius), 0f, 0f, 0f);
            var exclusionMin = new Vector4(exclusionMinRenderSpace, 0f);
            var exclusionMax = new Vector4(exclusionMaxRenderSpace, 0f);
            Span<byte> slot = _faceImage.AsSpan(
                checked((int)((uint)index * FaceSlotBytes)), checked((int)FaceSlotBytes));
            MemoryMarshal.Write(slot, in faceViewProjRenderSpace);
            MemoryMarshal.Write(slot.Slice(64), in lightPosRadius);
            MemoryMarshal.Write(slot.Slice(80), in noise);
            MemoryMarshal.Write(slot.Slice(96), in near);
            MemoryMarshal.Write(slot.Slice(112), in exclusionMin);
            MemoryMarshal.Write(slot.Slice(128), in exclusionMax);
            PackInteriorCut(slot);
        }

        /// <summary>Upload every packed slot in ONE whole-buffer write. Must run OUTSIDE the pass (before
        /// <see cref="BeginPass"/>), like the cascade pass's own upload, and covers offset 0 to the buffer size so
        /// Direct3D 11 takes its cheap whole-buffer route.</summary>
        public void UploadFaces(IGpuCommandList cl)
        {
            ArgumentNullException.ThrowIfNull(cl);
            cl.UpdateBuffer(_faceUbo, 0, (ReadOnlySpan<byte>)_faceImage);
        }

        /// <summary>Bind the atlas framebuffer. The FIRST call in the atlas's life also clears the whole thing to
        /// 1.0 (no caster) and depth to 1.0, by an ordinary whole-framebuffer clear with no scissor in force, so a
        /// row that is never rendered still reads as unshadowed. Every later row clear is
        /// <see cref="ClearRow"/>'s scissored quad.</summary>
        public void BeginPass(IGpuCommandList cl, PointShadowAtlas atlas)
        {
            ArgumentNullException.ThrowIfNull(cl);
            ArgumentNullException.ThrowIfNull(atlas);
            cl.SetFramebuffer(atlas.Framebuffer);
            if (atlas.IsCleared) return;
            cl.ClearColorTarget(0, new Primitives.Color(1f, 1f, 1f, 1f));
            cl.ClearDepthStencil(1f);
            atlas.IsCleared = true;
        }

        /// <summary>Clear one light row: scissor to the row's full width and draw the depth-ALWAYS clear quad, which
        /// writes 1.0 into every one of that row's six cells and resets their depth. Never
        /// <c>ClearColorTarget</c>: whether a clear honours the scissor differs per backend and a scissored draw
        /// does not (design decision 7). <see cref="BeginPass"/> must be bound.</summary>
        public void ClearRow(IGpuCommandList cl, PointShadowAtlas atlas, int slot)
        {
            ArgumentNullException.ThrowIfNull(cl);
            ArgumentNullException.ThrowIfNull(atlas);
            uint res = (uint)atlas.FaceResolution;
            cl.SetPipeline(_clearPipeline);
            cl.SetScissorRect(0, 0, (uint)Math.Clamp(slot, 0, atlas.Rows - 1) * res, atlas.Width, res);
            cl.SetGraphicsResourceSet(0, _set, 0);
            cl.Draw(3);
        }

        /// <summary>Bind one cell for the caster draws that follow: the pipeline its <paramref name="kind"/> asks
        /// for, the cell's scissor, and the slot <paramref name="packedIndex"/> named through the dynamic offset.
        /// <see cref="ShadowCastKind.None"/> is not a caster and is refused rather than silently drawn.</summary>
        public void BeginFace(IGpuCommandList cl, PointShadowAtlas atlas, int packedIndex, int face, int slot,
            ShadowCastKind kind)
        {
            ArgumentNullException.ThrowIfNull(cl);
            ArgumentNullException.ThrowIfNull(atlas);
            cl.SetPipeline(kind switch
            {
                ShadowCastKind.Dissolving => _dissolvePipeline,
                ShadowCastKind.DissolvingInverted => _dissolveInvertedPipeline,
                ShadowCastKind.Opaque => _pipeline,
                _ => throw new ArgumentOutOfRangeException(nameof(kind), kind,
                    "ShadowCastKind.None writes no depth, so it has no point-shadow pipeline."),
            });
            uint res = (uint)atlas.FaceResolution;
            cl.SetScissorRect(0, (uint)Math.Clamp(face, 0, PointShadowMath.FaceCount - 1) * res,
                (uint)Math.Clamp(slot, 0, atlas.Rows - 1) * res, res, res);
            cl.SetGraphicsResourceSet(0, _set, (uint)packedIndex * FaceSlotBytes);
            if (kind != ShadowCastKind.Opaque) cl.SetGraphicsResourceSet(1, _interiorCutBinding.Set!);
        }

        /// <summary>Draw one caster run into the CURRENTLY-BOUND cell: <paramref name="instanceCount"/> instances
        /// from <paramref name="instanceStart"/> of the model pass's shared instance buffer, so this pass costs no
        /// second upload. <see cref="BeginFace"/> must be bound.</summary>
        public void DrawCasterRun(IGpuCommandList cl, IGpuBuffer vb, IGpuBuffer ib, int indexCount,
            GpuIndexFormat indexFormat, IGpuBuffer instanceBuffer, uint instanceStart, uint instanceCount)
        {
            ArgumentNullException.ThrowIfNull(cl);
            cl.SetVertexBuffer(0, vb);
            cl.SetVertexBuffer(1, instanceBuffer);
            cl.SetIndexBuffer(ib, indexFormat);
            cl.DrawIndexed((uint)indexCount, instanceCount, 0, 0, instanceStart);
        }

        /// <summary>Reset the scissor to the full framebuffer after the pass, because the next pass expects a full
        /// one. Call once per <see cref="BeginPass"/>.</summary>
        public void EndPass(IGpuCommandList cl)
        {
            ArgumentNullException.ThrowIfNull(cl);
            cl.SetFullScissorRects();
        }

        // The buffer is created before the window set that reads it, so a refused set would strand the buffer.
        // Freeing it here is what lets a caller retry the same growth, exactly as the outline renderer's does.
        (IGpuBuffer Buffer, IGpuResourceSet Set, uint Slots) AllocateSlots(uint slots)
        {
            IGpuResourceFactory f = _gd.Factory;
            IGpuBuffer buffer = f.CreateBuffer(new GpuBufferDescription(slots * FaceSlotBytes, GpuBufferUsage.UniformBuffer));
            try
            {
                IGpuResourceSet set = f.CreateResourceSet(new GpuResourceSetDescription(
                    _layout, new GpuBufferRange(buffer, 0, FaceSlotBytes)));
                return (buffer, set, slots);
            }
            catch
            {
                ResourceConstruction.TryRelease(buffer.Dispose);
                throw;
            }
        }

        // The caster pipelines. The vertex stream is the model pass's, slot 0 per-vertex and slot 1 per-instance,
        // so the already-uploaded instance buffer binds unchanged and the dissolve variants simply declare three
        // more of its trailing elements. Depth test LESS-OR-EQUAL with write on, so the nearest caster wins a texel
        // against the row clear's 1.0. Scissor on, because the cell placement is a bake plus a scissor.
        IGpuPipeline BuildCasterPipeline(IGpuResourceFactory f, GpuOutputDescription outputs,
            IGpuShaderSet shaders, bool dissolve)
        {
            var vertexLayout = new GpuVertexLayoutDescription(
                new GpuVertexElement("Position", GpuVertexElementFormat.Float3),
                new GpuVertexElement("Normal", GpuVertexElementFormat.Float3),
                new GpuVertexElement("Color", GpuVertexElementFormat.Float4),
                new GpuVertexElement("TexCoord", GpuVertexElementFormat.Float2),
                new GpuVertexElement("Tangent", GpuVertexElementFormat.Float4));
            var instanceElements = new List<GpuVertexElement>
            {
                new GpuVertexElement("IModel0", GpuVertexElementFormat.Float4),
                new GpuVertexElement("IModel1", GpuVertexElementFormat.Float4),
                new GpuVertexElement("IModel2", GpuVertexElementFormat.Float4),
                new GpuVertexElement("IModel3", GpuVertexElementFormat.Float4),
                new GpuVertexElement("ITint", GpuVertexElementFormat.Float4),
                new GpuVertexElement("IEmissive", GpuVertexElementFormat.Float4),
                new GpuVertexElement("ISpecParams", GpuVertexElementFormat.Float4),
            };
            if (dissolve)
            {
                instanceElements.Add(new GpuVertexElement("IDynamic", GpuVertexElementFormat.Float1));
                instanceElements.Add(new GpuVertexElement("IDissolve", GpuVertexElementFormat.Float2));
                instanceElements.Add(new GpuVertexElement("IDissolveComplement", GpuVertexElementFormat.Float1));
            }
            var instanceLayout = new GpuVertexLayoutDescription(
                stride: ModelRenderer.InstanceData.SizeInBytes,
                instanceStepRate: 1,
                elements: instanceElements.ToArray());

            return f.CreateGraphicsPipeline(new GpuPipelineDescription
            {
                BlendFactor = Vector4.Zero,
                BlendAttachments = new[] { GpuBlendAttachment.OverrideBlend },
                DepthStencil = GpuDepthStencilState.DepthOnlyLessEqual,
                // No winding cull: see the type remarks. depthClip stays ON so the far plane (the light radius)
                // still clips, and the near plane clips too, which is correct for a point light (there is no
                // directional pancake to preserve here).
                Rasterizer = new GpuRasterizerState(GpuFaceCull.None, GpuPolygonFill.Solid, GpuFrontFace.Clockwise,
                    depthClipEnabled: true, scissorTestEnabled: true),
                Topology = GpuPrimitiveTopology.TriangleList,
                ResourceLayouts = dissolve ? new[] { _layout, _interiorCutLayout } : new[] { _layout },
                ShaderSet = shaders,
                VertexLayouts = new List<GpuVertexLayoutDescription> { vertexLayout, instanceLayout },
                Outputs = outputs,
            });
        }

        // The row-clear pipeline: a fullscreen triangle with no vertex inputs, depth ALWAYS and depth write on, so
        // one scissored draw resets a row's stored distance and its depth together.
        IGpuPipeline BuildClearPipeline(IGpuResourceFactory f, GpuOutputDescription outputs) =>
            f.CreateGraphicsPipeline(new GpuPipelineDescription
            {
                BlendFactor = Vector4.Zero,
                BlendAttachments = new[] { GpuBlendAttachment.OverrideBlend },
                DepthStencil = new GpuDepthStencilState(true, true, GpuComparison.Always),
                Rasterizer = new GpuRasterizerState(GpuFaceCull.None, GpuPolygonFill.Solid, GpuFrontFace.Clockwise,
                    depthClipEnabled: true, scissorTestEnabled: true),
                Topology = GpuPrimitiveTopology.TriangleList,
                ResourceLayouts = new[] { _layout },
                ShaderSet = _clearShaders,
                VertexLayouts = new List<GpuVertexLayoutDescription>(),
                Outputs = outputs,
            });

        public void Dispose()
        {
            var release = new ResourceRelease();
            ReleaseCoverage(ref release);
            ReleasePreparedFoliage(ref release);
            ReleaseSkinnedResources(ref release);
            release.FreeEach(_clearPipeline, _dissolveInvertedPipeline, _dissolvePipeline, _pipeline,
                _pendingFaces?.Set, _pendingFaces?.Buffer, _reservedFaces?.Set, _reservedFaces?.Buffer,
                _layoutFaces?.Set, _layoutFaces?.Buffer,
                _interiorCutBinding, _interiorCutLayout, _set, _faceUbo, _layout, _clearShaders,
                _dissolveInvertedShaders, _dissolveShaders, _shaders);
            release.Retry(_retired);
            release.ThrowIfFailed();
        }
    }
}
