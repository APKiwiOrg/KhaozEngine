using System;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Rendering;

namespace KhaozEngine.Render3D.Internal
{
    /// <summary>
    /// Owns the low-res GPU targets for one resolution: a 3-attachment MRT (lit color, encoded normal,
    /// linear depth), extended independently by RG16F motion and R8 key-shadow visibility when requested
    /// (<see cref="MotionAllocated"/>), plus a depth-stencil for the model pass, and two single-target ping-pong
    /// buffers for the post chain while the scene runs the chain over these targets (<see cref="PingsAllocated"/>).
    /// Recreated on resolution / mip-mode / MSAA-sample-count / bloom-enabled / HDR-format / motion / visibility change.
    /// Also owns an optional half-resolution ping-pong pair (<see cref="BloomA"/>/<see cref="BloomB"/>) for the
    /// bloom bright-pass + separable blur, allocated only while bloom is enabled (see <see cref="BloomAllocated"/>).
    /// The colour-carrying targets (lit colour + both ping-pong pairs) render at <c>R16G16B16A16Float</c> when
    /// <see cref="HdrColor"/> is set (over-range headroom for the tonemap) or <c>R8G8B8A8UNorm</c> otherwise (the
    /// legacy path). The encoded-normal (UNorm) and linear-depth (R32Float) attachments are format-fixed either way.
    /// </summary>
    /// <remarks>
    /// Under MSAA (<see cref="SampleCount"/> &gt; 1) the model pass renders into a MULTISAMPLED MRT
    /// (<see cref="MsColor"/> / <see cref="MsNormal"/> / <see cref="MsDepthColor"/> + a multisampled
    /// <see cref="DepthStencil"/>); those are resolved (<see cref="IGpuCommandList.ResolveTexture(IGpuTexture, IGpuTexture)"/>) into the
    /// single-sample <see cref="ColorTex"/> / <see cref="NormalTex"/> / <see cref="DepthColorTex"/> the post chain
    /// samples. Single-sample (the default) leaves <c>Ms*</c> null and <see cref="ColorTex"/> etc. ARE the MRT
    /// attachments - byte-identical to the pre-MSAA path.
    /// </remarks>
    internal sealed partial class RenderResources : IDisposable, IPostChainTargets
    {
        readonly IGpuDevice _gd;
        readonly GpuRetireQueue? _retired;

        public int Width { get; private set; }
        public int Height { get; private set; }

        /// <summary>Whether the colour-carrying targets (<see cref="ColorTex"/> / <see cref="MsColor"/> /
        /// <see cref="PingA"/> / <see cref="PingB"/> / <see cref="BloomA"/> / <see cref="BloomB"/>) render at
        /// <c>R16G16B16A16Float</c> (HDR headroom above 1.0 for the tonemap) rather than the legacy
        /// <c>R8G8B8A8UNorm</c>. Mirrors the <c>hdrColor</c> argument of the last <see cref="Create"/> /
        /// <see cref="Resize"/> call. The normal (UNorm) and linear-depth (R32Float) attachments are unaffected.</summary>
        public bool HdrColor { get; private set; }

        /// <summary>Whether the three blit-source colour targets (<see cref="ColorTex"/> / <see cref="PingA"/> /
        /// <see cref="PingB"/>) carry a full mip chain + <see cref="GpuTextureUsage.GenerateMipmaps"/>, so the final
        /// downscale blit can trilinear-filter a supersampled target correctly at ANY factor (see
        /// <see cref="Scene3D.WantsMipDownsample"/>). False = single-mip (the historical path): a 1:1 / upscale blit
        /// never needs mips, and a mip chain left ungenerated would feed the trilinear sampler undefined levels, so
        /// only the genuine MatchViewport-downscale case allocates them. The MRT's normal/linear-depth/depth-stencil
        /// attachments stay single-mip regardless (sampled only 1:1 by the edge pass).</summary>
        public bool Mipped { get; private set; }

        /// <summary>MSAA sample count of the model-pass MRT (1 = single-sample, the default). &gt; 1 makes
        /// <see cref="ModelFB"/>/<see cref="ColorDepthFB"/> multisampled; resolve to the single-sample post targets
        /// before the post chain.</summary>
        public int SampleCount { get; private set; }
        /// <summary>Whether the MRT is multisampled (<see cref="SampleCount"/> &gt; 1) and therefore needs a resolve.</summary>
        public bool Msaa => SampleCount > 1;

        /// <summary>Bumped every time <see cref="Create"/> (re)allocates the targets, INCLUDING same-size recreates
        /// (an MSAA sample-count, bloom, or HDR-format toggle recreates every texture at unchanged dimensions).
        /// Renderers that cache resource sets over these textures must compare this, not the dimensions: a
        /// dimension-based guard early-outs on a same-size recreate and leaves sets referencing disposed textures,
        /// which Metal tolerates silently but D3D11 and Vulkan fault on (caught by the first MSAA golden on the
        /// WARP and lavapipe CI legs).</summary>
        public int Generation { get; private set; }

        // Single-sample targets the POST chain samples (also the MRT attachments when SampleCount == 1).
        public IGpuTexture ColorTex = null!;
        internal bool HasResolvedColor { get; set; }

        /// <summary>Whether every target of the last allocation exists. A refused allocation leaves it clear.</summary>
        internal bool TargetsComplete { get; private set; }
        public IGpuTexture NormalTex = null!;
        public IGpuTexture DepthColorTex = null!;
        public IGpuTexture DepthStencil = null!;   // multisampled under MSAA (never sampled, only depth-tested)
        public IGpuFramebuffer ModelFB = null!;
        public IGpuFramebuffer ColorDepthFB = null!;

        // Multisampled MRT attachments (only allocated when Msaa; resolved into the single-sample targets above).
        public IGpuTexture? MsColor;
        public IGpuTexture? MsNormal;
        public IGpuTexture? MsDepthColor;

        /// <summary>The screen-space motion target (<see cref="MotionMath.Format"/>, internal size): the fourth colour
        /// attachment of <see cref="ModelFB"/> while temporal rendering is active, null otherwise. Cleared to
        /// <see cref="MotionMath.Sentinel"/> by the model pass, so background pixels carry it. Never multisampled,
        /// because temporal rendering is single-sample.</summary>
        public IGpuTexture? MotionTex;

        /// <summary>Whether <see cref="MotionTex"/> is allocated and attached (the <c>motion</c> argument of the last
        /// <see cref="Resize"/>).</summary>
        public bool MotionAllocated { get; private set; }

        public IGpuTexture PingA = null!, PingB = null!;
        public IGpuFramebuffer PingAFB = null!, PingBFB = null!;

        /// <summary>Whether <see cref="PingA"/> and <see cref="PingB"/> exist. Always, unless the temporal resolve runs
        /// the post chain over its display-size targets, no render in the frame presents through these ones and the edge
        /// outline does not run ahead of the resolve into them (Scene3D.TemporalResolve.cs). The post chain can only bind
        /// these targets while it is set.</summary>
        public bool PingsAllocated { get; private set; }

        /// <summary>Half-resolution ping-pong pair for the bloom bright-pass + separable blur (see
        /// <see cref="Internal.BloomMath.HalfResSize"/>). Allocated ONLY while <see cref="BloomAllocated"/> is set,
        /// which follows the last <see cref="Resize"/> and any <see cref="EnsureBloom"/> after it, so bloom off costs
        /// zero extra GPU memory, the historical pre-bloom footprint. Recreated alongside the main targets on any
        /// resize while bloom is wanted. Freed by the next resize after it is not, or by <see cref="EnsureBloom"/>,
        /// which adds or drops the pair alone at the current size.</summary>
        public IGpuTexture? BloomA;
        public IGpuTexture? BloomB;
        public IGpuFramebuffer? BloomAFB;
        public IGpuFramebuffer? BloomBFB;
        public int BloomWidth { get; private set; }
        public int BloomHeight { get; private set; }

        /// <summary>Whether the bloom half-res targets are currently allocated: the <c>bloomEnabled</c> argument of the
        /// last <see cref="Create"/>/<see cref="Resize"/> call, or the last <see cref="EnsureBloom"/> request after
        /// it.</summary>
        public bool BloomAllocated { get; private set; }

        /// <summary>Half- or quarter-resolution offset field the distortion pass accumulates signed screen-space UV
        /// offsets into (<c>R16G16Float</c>, no depth). Unlike the bloom pair it is allocated LAZILY per frame via
        /// <see cref="EnsureDistortion"/> (from Scene3D.RenderInternal), because whether any distortion sprite is
        /// queued is a per-frame decision, not a resize-time one. Null (the default, and any frame that queues no
        /// distortion sprite) costs zero GPU memory - byte-identical to before distortion existed.</summary>
        public IGpuTexture? DistortTex;
        public IGpuFramebuffer? DistortFB;
        public int DistortWidth { get; private set; }
        public int DistortHeight { get; private set; }

        /// <summary>Whether the distortion offset target is currently allocated (mirrors the last
        /// <see cref="EnsureDistortion"/> request). The post apply pass builds its resource set only while set.</summary>
        public bool DistortAllocated { get; private set; }

        // The divisor (2 = Full, 4 = Reduced) the current DistortTex was built for, so a quality change reallocates.
        int _distortDivisor;

        public RenderResources(IGpuDevice gd, int w, int h, bool hdrColor, bool visibility = false, GpuRetireQueue? retired = null)
        {
            _gd = gd; _retired = retired;
            Create(w, h, mipped: false, sampleCount: 1, bloomEnabled: false, hdrColor: hdrColor, motion: false, pings: true, visibility: ShadowVisibilityTargets.Requested(visibility, gd));
        }

        /// <summary>Recreate the targets when any argument other than <paramref name="pings"/> changed.
        /// <paramref name="motion"/> adds the motion target as a fourth model attachment, which a multisampled target
        /// refuses before anything is released. A change of <paramref name="pings"/> alone adds or drops the ping pair
        /// and keeps every other target (<see cref="EnsurePings"/>).</summary>
        public void Resize(int w, int h, bool mipped, int sampleCount, bool bloomEnabled, bool hdrColor, bool motion = false,
            bool pings = true, bool visibility = false)
        {
            visibility = ShadowVisibilityTargets.Requested(visibility, _gd);
            if (motion && sampleCount > 1)
                throw new ArgumentException(
                    "Temporal rendering is single-sample, so the motion target cannot join a multisampled model target.",
                    nameof(motion));
            if (TargetsComplete && w == Width && h == Height && mipped == Mipped && sampleCount == SampleCount
                && bloomEnabled == BloomAllocated && hdrColor == HdrColor && motion == MotionAllocated && visibility == VisibilityAllocated)
            {
                EnsurePings(pings);
                return;
            }
            TargetsComplete = false;
            HasResolvedColor = false;
            DisposeTargets(_retired);
            Create(w, h, mipped, sampleCount, bloomEnabled, hdrColor, motion, pings, visibility);
        }

        /// <summary>Add or drop the ping pair alone, at the current size, mip mode and colour format, keeping every other
        /// target. Adding creates without releasing anything, so a render later in a frame can add the pair while an
        /// earlier render's commands still read the other targets. Dropping retires the pair when a queue is supplied, otherwise drains first. A change bumps
        /// <see cref="Generation"/>.</summary>
        public void EnsurePings(bool wanted)
        {
            if (wanted == PingsAllocated) return;
            if (wanted) CreatePings();
            else
            {
                if (_retired is null) _gd.WaitForIdle();
                DisposePings(_retired);
            }
            Generation++;
        }

        /// <summary>Add or drop the half-resolution bloom pair alone, at the current size and colour format, keeping every
        /// other target, as <see cref="EnsurePings"/> does for the ping pair. <see cref="Resize"/> instead recreates
        /// everything on a bloom change, which replaces targets an earlier render's recorded commands may still
        /// read, so a render later in a frame adds the pair through this. A change bumps <see cref="Generation"/>.</summary>
        public void EnsureBloom(bool wanted)
        {
            if (wanted == BloomAllocated) return;
            if (wanted) CreateBloom();
            else
            {
                if (_retired is null) _gd.WaitForIdle();
                DisposeBloom(_retired);
            }
            Generation++;
        }

        IGpuTexture Tex(uint w, uint h, GpuPixelFormat fmt, GpuTextureUsage usage, uint mipLevels = 1, uint samples = 1) =>
            _gd.Factory.CreateTexture(new GpuTextureDescription(w, h, fmt, usage, mipLevels, 1, samples));

        void Create(int w, int h, bool mipped, int sampleCount, bool bloomEnabled, bool hdrColor, bool motion, bool pings, bool visibility = false)
        {
            Generation++;
            Width = w; Height = h; Mipped = mipped; SampleCount = sampleCount < 1 ? 1 : sampleCount;
            HdrColor = hdrColor;
            MotionAllocated = motion;
            uint uw = (uint)w, uh = (uint)h, s = (uint)SampleCount;
            var rt = GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled;
            // The colour-carrying targets go float16 in HDR mode for over-range headroom. The encoded-normal (UNorm)
            // and linear-depth (R32Float) attachments are format-fixed regardless.
            var colorFmt = hdrColor ? GpuPixelFormat.R16G16B16A16Float : GpuPixelFormat.R8G8B8A8UNorm;

            // The blit-source colour targets get a full mip chain (+ GenerateMipmaps) only when the final blit is a
            // genuine downscale (MatchViewport supersampling); the trilinear sampler then picks LOD ~= log2(ratio) so
            // 3:1 / 4:1 stop under-sampling. mip 0 is the render target; the chain is regenerated per frame before the
            // blit. The MRT's other attachments are only ever sampled 1:1 by the edge pass, so they stay single-mip.
            uint blitMips = mipped ? SplatMaterialConfig.MipLevelCount(w, h) : 1u;
            var blitRt = mipped ? rt | GpuTextureUsage.GenerateMipmaps : rt;

            // Single-sample targets the post chain samples. Under MSAA these are the RESOLVE destinations; otherwise
            // they ARE the MRT attachments (the historical path).
            HasResolvedColor = false;
            ColorTex = Tex(uw, uh, colorFmt, blitRt, blitMips);
            NormalTex = Tex(uw, uh, GpuPixelFormat.R8G8B8A8UNorm, rt);
            DepthColorTex = Tex(uw, uh, GpuPixelFormat.R32Float, rt);
            CreateVisibility(uw, uh, s, visibility);

            if (Msaa)
            {
                // Multisampled MRT (render target only; a multisampled texture cannot be sampled directly). The
                // depth-stencil is multisampled too; it is only depth-tested (never sampled), so it needs no resolve.
                var rtOnly = GpuTextureUsage.RenderTarget;
                MsColor = Tex(uw, uh, colorFmt, rtOnly, 1, s);
                MsNormal = Tex(uw, uh, GpuPixelFormat.R8G8B8A8UNorm, rtOnly, 1, s);
                MsDepthColor = Tex(uw, uh, GpuPixelFormat.R32Float, rtOnly, 1, s);
                DepthStencil = Tex(uw, uh, GpuPixelFormat.D32FloatS8UInt, GpuTextureUsage.DepthStencil, 1, s);
                ModelFB = CreateModelFramebuffer(MsColor, MsNormal, MsDepthColor);
                ColorDepthFB = _gd.Factory.CreateFramebuffer(DepthStencil, MsColor);
            }
            else
            {
                DepthStencil = Tex(uw, uh, GpuPixelFormat.D32FloatS8UInt, GpuTextureUsage.DepthStencil);
                // While temporal rendering is active every opaque path writes motion in the same pass as colour,
                // normal and depth, so the target rides as a fourth attachment (MotionMath).
                MotionTex = motion ? Tex(uw, uh, MotionMath.Format, rt) : null;
                ModelFB = CreateModelFramebuffer(ColorTex, NormalTex, DepthColorTex);
                // Lit color attachment + the scene depth-stencil, so the ground-decal pass can blend into ColorTex AND
                // use a read-only hardware depth test to reject no-geometry background pixels (cleared to the far
                // plane), while sampling the separate linear-depth texture (DepthColorTex) for world reconstruction.
                ColorDepthFB = _gd.Factory.CreateFramebuffer(DepthStencil, ColorTex);
            }

            if (pings) CreatePings();
            else PingsAllocated = false;

            if (bloomEnabled) CreateBloom();
            else
            {
                BloomAllocated = false;
                BloomWidth = 0; BloomHeight = 0;
            }
            TargetsComplete = true;
        }

        // The half-resolution bloom pair, in the colour format and size Create recorded.
        void CreateBloom()
        {
            var rt = GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled;
            var colorFmt = HdrColor ? GpuPixelFormat.R16G16B16A16Float : GpuPixelFormat.R8G8B8A8UNorm;
            var (bw, bh) = BloomMath.HalfResSize(Width, Height);
            BloomWidth = bw; BloomHeight = bh;
            uint ubw = (uint)bw, ubh = (uint)bh;
            BloomA = Tex(ubw, ubh, colorFmt, rt);
            BloomB = Tex(ubw, ubh, colorFmt, rt);
            BloomAFB = _gd.Factory.CreateFramebuffer(null, BloomA);
            BloomBFB = _gd.Factory.CreateFramebuffer(null, BloomB);
            BloomAllocated = true;
        }

        void DisposeBloom(GpuRetireQueue? retired)
        {
            ResourceRetirement.Free(BloomAFB, retired); ResourceRetirement.Free(BloomBFB, retired); ResourceRetirement.Free(BloomA, retired); ResourceRetirement.Free(BloomB, retired);
            BloomAFB = BloomBFB = null; BloomA = BloomB = null;
            BloomWidth = 0; BloomHeight = 0;
            BloomAllocated = false;
        }

        // The post chain's full-size ping pair, in the colour format, mip mode and size Create recorded.
        void CreatePings()
        {
            var rt = GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled;
            var colorFmt = HdrColor ? GpuPixelFormat.R16G16B16A16Float : GpuPixelFormat.R8G8B8A8UNorm;
            uint blitMips = Mipped ? SplatMaterialConfig.MipLevelCount(Width, Height) : 1u;
            var blitRt = Mipped ? rt | GpuTextureUsage.GenerateMipmaps : rt;
            PingA = Tex((uint)Width, (uint)Height, colorFmt, blitRt, blitMips);
            PingB = Tex((uint)Width, (uint)Height, colorFmt, blitRt, blitMips);
            PingAFB = _gd.Factory.CreateFramebuffer(null, PingA);
            PingBFB = _gd.Factory.CreateFramebuffer(null, PingB);
            PingsAllocated = true;
        }

        void DisposePings(GpuRetireQueue? retired)
        {
            ResourceRetirement.Free(PingAFB, retired); ResourceRetirement.Free(PingBFB, retired); ResourceRetirement.Free(PingA, retired); ResourceRetirement.Free(PingB, retired);
            PingAFB = PingBFB = null!;
            PingA = PingB = null!;
            PingsAllocated = false;
        }

        /// <summary>Resolve the multisampled MRT's depth into the single-sample <see cref="DepthColorTex"/> that the
        /// ground-decal pass + post edge pass sample. Call after the geometry passes that matter to the caller, before
        /// a decal pass. Does NOT touch <see cref="NormalTex"/> - see <see cref="ResolveDepthNormal"/> for why that
        /// distinction is load-bearing. No-op when not <see cref="Msaa"/>.</summary>
        public void ResolveDepth(IGpuCommandList cl)
        {
            if (Msaa) cl.ResolveTexture(MsDepthColor!, DepthColorTex);
        }

        /// <summary>Resolve the multisampled MRT's depth AND encoded normal into the single-sample
        /// <see cref="DepthColorTex"/> / <see cref="NormalTex"/> that the ground-decal pass + post edge pass sample.
        /// No-op when not <see cref="Msaa"/>.
        /// <para>
        /// The NORMAL is resolved here, with the depth, rather than later with the colour: the ground-decal pass reads
        /// it (every main-pass decal needs surface orientation to tell a terrain dip from the top of a cliff face)
        /// and would otherwise sample a stale resolve under MSAA. The colour, which the decals DO write, still
        /// resolves after them in <see cref="ResolveColor"/>.
        /// </para>
        /// <para>
        /// CALL THIS ONLY WHERE EVERY NORMAL WRITER IS DONE. Model, textured billboards, beams, trails and overlay
        /// meshes all bind ModelFB and write the normal attachment; every later pass (sky/starfield, decals, water,
        /// particles) binds ColorDepthFB and cannot. The MAIN decal pass sits after all of them, so it gets this.
        /// The blob-shadow decal pass does NOT: it runs early, before the billboards/beams/trails/overlay meshes, so
        /// resolving the normal there would publish an incomplete one. It calls <see cref="ResolveDepth"/> instead,
        /// which is correct because the blob-shadow pass disables the main-pass receiver gate and never reads the
        /// normal.
        /// </para></summary>
        public void ResolveDepthNormal(IGpuCommandList cl)
        {
            if (!Msaa) return;
            cl.ResolveTexture(MsDepthColor!, DepthColorTex);
            cl.ResolveTexture(MsNormal!, NormalTex);
        }

        /// <summary>Resolve scene color after the last color writer and before the post chain.</summary>
        public void ResolveColor(IGpuCommandList cl)
        {
            if (Msaa) cl.ResolveTexture(MsColor!, ColorTex);
            if (MsLitVisibilityTex is not null) cl.ResolveTexture(MsLitVisibilityTex, LitVisibilityTex!);
        }

        /// <summary>Lazily (re)allocate or free the distortion offset target (<c>R16G16Float</c>) to match
        /// <paramref name="wanted"/> at <see cref="Width"/>/<see cref="Height"/> divided by <paramref name="divisor"/>
        /// (2 = Full, 4 = Reduced). Called once per frame from Scene3D.RenderInternal BEFORE the post chain: a frame
        /// that queues distortion sprites requests it, a frame that queues none (or a resize, via
        /// <see cref="DisposeTargets"/>) frees it. A (re)allocate or free bumps <see cref="Generation"/> so the post
        /// apply resource set rebinds over the new target. A no-op (early return, no Generation bump) when already
        /// allocated at the requested size and divisor, so a steady stream of distortion frames does not thrash.</summary>
        public void EnsureDistortion(bool wanted, int divisor)
        {
            if (divisor < 1) divisor = 1;
            if (wanted)
            {
                int dw = Math.Max(1, Width / divisor), dh = Math.Max(1, Height / divisor);
                if (DistortAllocated && dw == DistortWidth && dh == DistortHeight && divisor == _distortDivisor) return;
                DisposeDistortion(_retired);
                DistortWidth = dw; DistortHeight = dh; _distortDivisor = divisor;
                DistortTex = Tex((uint)dw, (uint)dh, GpuPixelFormat.R16G16Float, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled);
                DistortFB = _gd.Factory.CreateFramebuffer(null, DistortTex);
                DistortAllocated = true;
                Generation++;
            }
            else
            {
                if (!DistortAllocated) return;
                DisposeDistortion(_retired);
                Generation++;
            }
        }

        // Mid-life replacement retires the old graph. Standalone owners without a queue drain before freeing it.

        // Free the distortion target and reset its bookkeeping. Called by EnsureDistortion (on a free / size or
        // divisor change) and by DisposeTargets (a resize disposes it, the next frame's EnsureDistortion re-lazies).
        void DisposeDistortion(GpuRetireQueue? retired)
        {
            if (retired is null && (DistortFB != null || DistortTex != null)) _gd.WaitForIdle();
            ResourceRetirement.Free(DistortFB, retired); ResourceRetirement.Free(DistortTex, retired);
            DistortFB = null; DistortTex = null;
            DistortWidth = 0; DistortHeight = 0; _distortDivisor = 0;
            DistortAllocated = false;
        }

        void DisposeTargets(GpuRetireQueue? retired)
        {
            if (retired is null && (ModelFB != null || ColorTex != null)) _gd.WaitForIdle();   // includes partial allocation
            DisposeDistortion(retired);
            ReleaseAmbientOcclusion(retired);
            ResourceRetirement.Free(ModelFB, retired); ResourceRetirement.Free(ColorDepthFB, retired);
            ResourceRetirement.Free(ColorTex, retired); ResourceRetirement.Free(NormalTex, retired); ResourceRetirement.Free(DepthColorTex, retired); ResourceRetirement.Free(DepthStencil, retired);
            ResourceRetirement.Free(MsColor, retired); ResourceRetirement.Free(MsNormal, retired); ResourceRetirement.Free(MsDepthColor, retired);
            MsColor = MsNormal = MsDepthColor = null;
            ResourceRetirement.Free(MotionTex, retired);
            MotionTex = null;
            DisposeVisibility(retired);
            DisposePings(retired);
            DisposeBloom(retired);
            ModelFB = ColorDepthFB = null!;
            ColorTex = NormalTex = DepthColorTex = DepthStencil = null!;
        }

        // IPostChainTargets: the internal-resolution chain, whose one source is the lit colour. Width, Height,
        // Generation, BloomAllocated, BloomWidth, BloomHeight and DistortAllocated are the public properties above.
        int IPostChainTargets.SourceSlotCount => 1;
        int IPostChainTargets.SourceSlot => 0;
        IGpuTexture IPostChainTargets.Source(int slot) => ColorTex;
        IGpuTexture IPostChainTargets.NormalTex => NormalTex;
        IGpuTexture IPostChainTargets.DepthColorTex => DepthColorTex;
        IGpuTexture IPostChainTargets.PingA => PingsAllocated ? PingA : throw NoPings();
        IGpuTexture IPostChainTargets.PingB => PingsAllocated ? PingB : throw NoPings();
        IGpuFramebuffer IPostChainTargets.PingAFB => PingsAllocated ? PingAFB : throw NoPings();
        IGpuFramebuffer IPostChainTargets.PingBFB => PingsAllocated ? PingBFB : throw NoPings();
        IGpuTexture? IPostChainTargets.BloomA => BloomA;
        IGpuTexture? IPostChainTargets.BloomB => BloomB;
        IGpuFramebuffer? IPostChainTargets.BloomAFB => BloomAFB;
        IGpuFramebuffer? IPostChainTargets.BloomBFB => BloomBFB;
        IGpuTexture? IPostChainTargets.DistortTex => DistortTex;

        static InvalidOperationException NoPings() => new(
            "The internal targets hold no ping pair while the temporal resolve runs the post chain over its display "
            + "targets. Request the pair through RenderResources.EnsurePings before binding these targets to the chain.");

        public void Dispose() => DisposeTargets(null);
    }
}
