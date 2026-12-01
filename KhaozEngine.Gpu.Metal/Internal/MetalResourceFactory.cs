using System;
using KhaozEngine.Gpu.Internal;
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using KhaozEngine.Gpu.Metal.Internal.ObjC;

namespace KhaozEngine.Gpu.Metal.Internal
{
    /// <summary>
    /// THE SEAM'S <see cref="IGpuResourceFactory"/>, and as of row 12 EVERY member of it is live.
    ///
    /// <para><b>THE not-yet LEDGER IS GONE FROM THIS TYPE, which is the discipline rather than a cleanup.</b> This
    /// file carried a <c>NotBuiltYet</c> helper and one row constant per refusing member, and the rule was that a
    /// row filling a member deletes its entry. Row 12 filled the last one, so the helper and both constants went
    /// with it: a refusal nothing can reach is a claim that this factory is unfinished, and a reader who
    /// found it would be misled by it. <c>MetalCommandList.Unbuilt.cs</c> carried the same kind of ledger until
    /// row 14 filled its last member and deleted the file, so no ledger of that sort is left in the package.</para>
    ///
    /// <para><b>WHAT IS LIVE HERE IS BUFFERS, TEXTURES, SAMPLERS AND FENCES.</b> Every one of those is a plain
    /// object with no encoder, no pipeline and no shader behind it, which is exactly the boundary section 18 draws
    /// around this row so it can parallelise with the command list. <see cref="CreateCommandList"/> is live too,
    /// and it is the one member here the resource row does not own: row 7 built the list and this hands it out.</para>
    ///
    /// <para><b>AND SHADERS ARE LIVE AS OF ROW 9</b> (https://github.com/APKiwiOrg/KhaozEngine/issues/575), which
    /// is the row that had to land before pipelines because a pipeline is created from a library and a function.
    /// Both shader members run the whole device-free path (GLSL to SPIR-V, SPIR-V to MSL under the pin, the
    /// entry-point read, the id-keyed binding join) and then make two native calls.</para>
    ///
    /// <para><b>LAYOUTS AND SETS ARE LIVE AS OF ROW 10</b> (https://github.com/APKiwiOrg/KhaozEngine/issues/576),
    /// and they are the two members here that touch NOTHING native at all: Metal has no layout object and this
    /// backend declines argument buffers (M-B6), so both are resolved managed data and both bodies are plain.</para>
    ///
    /// <para><b>AND BOTH PIPELINES ARE LIVE AS OF ROW 11</b> (https://github.com/APKiwiOrg/KhaozEngine/issues/577),
    /// the row that consumes rows 9 and 10 together: a pipeline is created from the shader set's functions and
    /// checked against the declared layouts, and it is the only caller of
    /// <c>MetalShaderIndexTable.RequireLayoutShape</c>.</para>
    ///
    /// <para><b>AND THE FRAMEBUFFER THEY DRAW INTO IS LIVE AS OF ROW 12</b>
    /// (https://github.com/APKiwiOrg/KhaozEngine/issues/578), which is the member that closed this type's ledger.
    /// It aggregates borrowed texture handles and creates nothing native at all.</para>
    ///
    /// <para><b>CREATION IS FREE-THREADED AND TAKES NO LOCK AT ALL (M-W8).</b> An <c>MTLDevice</c> is documented
    /// thread-safe and none of these calls touches shared state: the setup command buffer is the only thing in
    /// this row with a lock, and creation never appends to it because texture creation issues no command buffer
    /// (M-M9).</para>
    ///
    /// <para><b>EVERY BODY OPENS AN AUTORELEASE POOL (M-N5).</b> A descriptor is an autoreleased object in every
    /// case where it is not created through <c>alloc</c>, and the class lookups underneath these calls return
    /// autoreleased objects too. <c>MetalAutoreleaseArchitectureTests</c> walks the IL rather than trusting this
    /// paragraph.</para>
    /// </summary>
    internal sealed class MetalResourceFactory : IGpuResourceFactory
    {
        readonly MetalGpuDevice _device;

        MetalShaderCompiler? _shaders;

        internal MetalResourceFactory(MetalGpuDevice device)
        {
            ArgumentNullException.ThrowIfNull(device);
            _device = device;
        }

        /// <inheritdoc/>
        /// <remarks>Shared storage, and M-M6's creation refusal for a buffer that is both a uniform and a
        /// structured buffer. A <c>UniformBuffer</c>-usage buffer is cut into the device's ring segments
        /// (M-M3) and everything else takes the incumbent's four-byte size rounding. See
        /// <see cref="MetalBufferPolicy"/> and <see cref="MetalRingStride"/>.</remarks>
        public IGpuBuffer CreateBuffer(in GpuBufferDescription d)
        {
            // The guard is INLINE at every one of these three sites rather than factored into a helper, because
            // CA1416 reads the guard property at the call site and a helper hides it. Warnings are errors here,
            // so the compiler is what keeps the macOS boundary rather than a convention (M-P1).
            if (!KhaozEngineMetal.IsPlatformSupported) throw PlatformRefusalForTests("A GPU buffer");
            return CreateBufferOnMacOs(d);
        }

        /// <inheritdoc/>
        /// <remarks>A Private <c>MTLTexture</c>, or a Shared <c>MTLBuffer</c> for a staging texture (M-M2, M-C5).
        /// No command buffer is issued and no view is created (M-M9, M-M10).</remarks>
        public IGpuTexture CreateTexture(in GpuTextureDescription d)
        {
            if (!KhaozEngineMetal.IsPlatformSupported) throw PlatformRefusalForTests("A GPU texture");
            return CreateTextureOnMacOs(d);
        }

        /// <inheritdoc/>
        /// <remarks>Every value the seam does not expose is hardcoded to what the incumbent hardcoded, the
        /// incumbent's compare-function conditional is resolved rather than reproduced, and its border-colour one
        /// is diverged from: a <see cref="GpuSamplerAddress.Border"/> mode on a device without border colours is
        /// refused by name here rather than aborting the process under the debug layer. See
        /// <see cref="MetalSamplerPolicy"/>.</remarks>
        public IGpuSampler CreateSampler(in GpuSamplerDescription d)
        {
            if (!KhaozEngineMetal.IsPlatformSupported) throw PlatformRefusalForTests("A GPU sampler");
            return CreateSamplerOnMacOs(d);
        }

        /// <inheritdoc/>
        /// <remarks>No capability gate in front of it, because <c>SupportsCompletionFences</c> is unconditionally
        /// true on this backend: the device timeline is one <c>MTLSharedEvent</c> and a fence is a target on
        /// it.</remarks>
        public IGpuFence CreateFence() => _device.Timeline.CreateFence();

        /// <inheritdoc/>
        public IGpuTimestampPool CreateTimestampPool(uint capacity)
            => new MetalTimestampPool(_device.TimestampApi
                ?? throw new GpuTimestampUnsupportedException(GpuTimestampRefusal.TimestampUnsupported, "This Metal device has no timestamp counter API.") { Backend = GpuBackendKind.MetalNative, Command = nameof(CreateTimestampPool) },
                _device.Timeline, _device.Liveness, capacity);

        /// <inheritdoc/>
        /// <remarks>
        /// AN AGGREGATE OF BORROWED TEXTURE HANDLES AND NOTHING ELSE. It creates no native object, takes no lock
        /// and issues no command buffer, because a Metal render pass is a descriptor built per pass rather than a
        /// driver object to cache: there is no render pass and no framebuffer object here to invalidate on a
        /// resize. See <see cref="MetalFramebuffer"/>.
        /// <para>
        /// IT IS THE ONE MEMBER HERE WITH NO <c>OnMacOs</c> HALF, and that follows rather than being an
        /// exception: with nothing native to make there is nothing for the platform guard to protect, and the
        /// textures it aggregates were already refused off macOS at their own creation.
        /// </para>
        /// </remarks>
        public IGpuFramebuffer CreateFramebuffer(IGpuTexture? depth, params IGpuTexture[] colour)
        {
            ArgumentNullException.ThrowIfNull(colour);

            var textures = new MetalTexture[colour.Length];
            for (int i = 0; i < colour.Length; i++)
            {
                textures[i] = MetalResourceOwnership.Require<MetalTexture>(colour[i], _device.Liveness,
                    nameof(colour));
            }

            MetalTexture? depthTexture = depth is null
                ? null
                : MetalResourceOwnership.Require<MetalTexture>(depth, _device.Liveness, nameof(depth));

            return new MetalFramebuffer(depthTexture, textures);
        }

        /// <inheritdoc/>
        /// <remarks>
        /// A COPIED ELEMENT ARRAY AND NOTHING ELSE. Metal has no layout object to create, and the per-kind
        /// declaration-order arithmetic the incumbent's <c>MTLResourceLayout</c> carries is deliberately absent
        /// (2.2b): the authority for where a resource landed is <see cref="MetalShaderIndexTable"/>. See
        /// <see cref="MetalResourceLayout"/>.
        /// <para>
        /// NO PLATFORM GUARD, unlike every member above it, because there is no native call to guard. The guards
        /// exist so CA1416 can see the macOS boundary at an <c>objc_msgSend</c> site, and a layout reaches none.
        /// </para>
        /// </remarks>
        public IGpuResourceLayout CreateResourceLayout(in GpuResourceLayoutDescription d)
            => new MetalResourceLayout(_device.Liveness, d);

        /// <inheritdoc/>
        /// <remarks>Every element resolved ONCE, here, into the handle and the three numbers a bind writes. No
        /// native call and no argument buffer (M-B6). See <see cref="MetalResourceSet"/>.</remarks>
        public IGpuResourceSet CreateResourceSet(in GpuResourceSetDescription d)
            => new MetalResourceSet(_device.Liveness, d);

        /// <inheritdoc/>
        /// <remarks>
        /// GLSL in, an <c>MTLLibrary</c> and an <c>MTLFunction</c> per stage out, plus the binding table read off
        /// the emission (M-B1, section 2.2b). Everything except the two native calls is device-free and asserted
        /// over every shipped program on every leg. See <see cref="MetalShaderBuild"/> and
        /// <see cref="MetalShaderIndexTable"/>.
        /// </remarks>
        public IGpuShaderSet CreateShadersFromSpirv(string vertGlsl, string fragGlsl)
            => CreateShadersFromSpirv(vertGlsl, fragGlsl, default);

        /// <inheritdoc/>
        public IGpuShaderSet CreateShadersFromSpirv(string vertGlsl, string fragGlsl, GpuShaderCompileOptions vertexOptions)
        {
            GpuShaderRequestObservation.Observe(GpuBackendKind.MetalNative, vertGlsl, fragGlsl, vertexOptions);
            if (!KhaozEngineMetal.IsPlatformSupported) throw PlatformRefusalForTests("A GPU shader set");
            return CreateShaderSetOnMacOs(vertGlsl, fragGlsl, vertexOptions);
        }

        /// <inheritdoc/>
        public IGpuShaderSet CreateShaders(GpuShaderProgram program)
        {
            ArgumentNullException.ThrowIfNull(program);
            GpuShaderRequestObservation.Observe(GpuBackendKind.MetalNative, program);
            if (!KhaozEngineMetal.IsPlatformSupported) throw PlatformRefusalForTests("A GPU shader set");
            return CreateShaderSetOnMacOs(program);
        }

        /// <inheritdoc/>
        /// <remarks>The compute sibling, with the workgroup size read out of the SPIR-V module rather than taken
        /// from a description nothing validates.</remarks>
        public IGpuComputeShader CreateComputeShaderFromSpirv(string computeGlsl)
            => CreateComputeShaderFromSpirv(computeGlsl, default);

        /// <inheritdoc/>
        public IGpuComputeShader CreateComputeShaderFromSpirv(string computeGlsl, GpuShaderCompileOptions options)
        {
            GpuShaderRequestObservation.Observe(GpuBackendKind.MetalNative, computeGlsl, options);
            if (!KhaozEngineMetal.IsPlatformSupported) throw PlatformRefusalForTests("A GPU compute shader");
            return CreateComputeShaderOnMacOs(computeGlsl, options);
        }

        /// <inheritdoc/>
        public IGpuComputeShader CreateComputeShader(GpuComputeProgram program)
        {
            ArgumentNullException.ThrowIfNull(program);
            GpuShaderRequestObservation.Observe(GpuBackendKind.MetalNative, program);
            if (!KhaozEngineMetal.IsPlatformSupported) throw PlatformRefusalForTests("A GPU compute shader");
            return CreateComputeShaderOnMacOs(program);
        }

        /// <inheritdoc/>
        /// <remarks>
        /// An <c>MTLRenderPipelineState</c> plus, for a pipeline with a depth output, an
        /// <c>MTLDepthStencilState</c>. Everything the pipeline DECIDES is resolved and refused on device-free
        /// first (<see cref="MetalGraphicsPipelinePlan"/>), including 2.2b's layout-shape check and M-B2's
        /// vertex-stream collision assertion, so the two native calls are handed a description that has already
        /// been checked. See <see cref="MetalGraphicsPipeline"/>.
        /// </remarks>
        public IGpuPipeline CreateGraphicsPipeline(in GpuPipelineDescription d)
        {
            if (!KhaozEngineMetal.IsPlatformSupported) throw PlatformRefusalForTests("A graphics pipeline");
            return CreateGraphicsPipelineOnMacOs(d);
        }

        /// <inheritdoc/>
        /// <remarks>One <c>MTLComputePipelineState</c>, created from the kernel FUNCTION rather than from a
        /// descriptor (<see cref="MTLComputePipelineState"/> carries that argument). See
        /// <see cref="MetalComputePipeline"/>.</remarks>
        public IGpuComputePipeline CreateComputePipeline(in GpuComputePipelineDescription d)
        {
            if (!KhaozEngineMetal.IsPlatformSupported) throw PlatformRefusalForTests("A compute pipeline");
            return CreateComputePipelineOnMacOs(d);
        }

        /// <inheritdoc/>
        /// <remarks>
        /// THE SEAM'S ONLY ROUTE TO A LIST, and the row 6 and row 7 join. Row 6 built this factory with the
        /// member refusing and naming row 7, and row 7 built <c>MetalGpuDevice.CreateCommandList</c> saying this
        /// is what would call it. It does, so a consumer holding an <c>IGpuDevice</c> can record and submit
        /// without naming anything internal, which is what makes the two rows one feature rather than two halves.
        /// <para>
        /// The list is created by the DEVICE rather than assembled here, because a list needs the device's
        /// command-buffer source, its uncommitted-buffer counter and the device itself as the owner token the
        /// submit path compares by reference, and a factory that reached for all three would be the second place
        /// that knowledge lived.
        /// </para>
        /// </remarks>
        public IGpuCommandList CreateCommandList()
        {
            if (!KhaozEngineMetal.IsPlatformSupported) throw PlatformRefusalForTests("A GPU command list");
            return _device.CreateCommandList();
        }

        [SupportedOSPlatform("macos")]
        [MethodImpl(MethodImplOptions.NoInlining)]
        IGpuBuffer CreateBufferOnMacOs(in GpuBufferDescription d)
        {
            using ObjCAutoreleasePool pool = ObjCAutoreleasePool.Enter();
            return MetalBuffer.Create(_device.Handle, _device.Liveness, d, _device.Rings, _device.Memory);
        }

        [SupportedOSPlatform("macos")]
        [MethodImpl(MethodImplOptions.NoInlining)]
        IGpuTexture CreateTextureOnMacOs(in GpuTextureDescription d)
        {
            using ObjCAutoreleasePool pool = ObjCAutoreleasePool.Enter();
            return MetalTexture.Create(_device.Handle, _device.Liveness, d, _device.Memory);
        }

        [SupportedOSPlatform("macos")]
        [MethodImpl(MethodImplOptions.NoInlining)]
        IGpuSampler CreateSamplerOnMacOs(in GpuSamplerDescription d)
        {
            using ObjCAutoreleasePool pool = ObjCAutoreleasePool.Enter();
            return MetalSampler.Create(_device.Handle, _device.Liveness, d, _device.SupportsBorderColor);
        }

        // No pool at these two, unlike every other body here, and that is not an oversight: the compiler opens
        // one around the native half itself, because the device-free emission in front of it is the expensive
        // part and holding a pool across four seconds of glslang and SPIRV-Cross would be holding it for nothing.
        [SupportedOSPlatform("macos")]
        [MethodImpl(MethodImplOptions.NoInlining)]
        IGpuShaderSet CreateShaderSetOnMacOs(string vertGlsl, string fragGlsl, GpuShaderCompileOptions options)
            => Shaders.CreateShaderSet(vertGlsl, fragGlsl, options);

        [SupportedOSPlatform("macos")]
        [MethodImpl(MethodImplOptions.NoInlining)]
        IGpuShaderSet CreateShaderSetOnMacOs(GpuShaderProgram program) => Shaders.CreateShaderSet(program);

        [SupportedOSPlatform("macos")]
        [MethodImpl(MethodImplOptions.NoInlining)]
        IGpuComputeShader CreateComputeShaderOnMacOs(string computeGlsl, GpuShaderCompileOptions options)
            => Shaders.CreateComputeShader(computeGlsl, options);

        [SupportedOSPlatform("macos")]
        [MethodImpl(MethodImplOptions.NoInlining)]
        IGpuComputeShader CreateComputeShaderOnMacOs(GpuComputeProgram program) => Shaders.CreateComputeShader(program);

        // NO POOL AT EITHER OF THESE TWO, for the same reason the shader pair above has none: the pipeline opens
        // one around its own native half, and the device-free resolution in front of it (the ownership checks,
        // the layout-shape check, the vertex plan and every format map) reaches no Objective-C at all.
        [SupportedOSPlatform("macos")]
        [MethodImpl(MethodImplOptions.NoInlining)]
        IGpuPipeline CreateGraphicsPipelineOnMacOs(in GpuPipelineDescription d)
            => MetalGraphicsPipeline.Create(_device.Handle, _device.Liveness, d, _device.ReadCounterMetadata);

        [SupportedOSPlatform("macos")]
        [MethodImpl(MethodImplOptions.NoInlining)]
        IGpuComputePipeline CreateComputePipelineOnMacOs(in GpuComputePipelineDescription d)
            => MetalComputePipeline.Create(_device.Handle, _device.Liveness, d, _device.ReadCounterMetadata);

        // Created on first use rather than in the constructor, so a device that never compiles a shader never
        // builds one, and so the factory's constructor stays free of anything that could throw.
        //
        // AND THE LAZY IS UNSYNCHRONIZED ON A PATH THIS TYPE'S HEADER CALLS FREE-THREADED, which is a benign race
        // rather than a hole in that claim. Two threads reaching this at once both construct, both assign, and
        // the loser's instance is dropped for the GC: the reference assignment is atomic so no caller can see a
        // half-built one, the constructor allocates nothing native and holds no handle it would have to release,
        // and the compiler itself is stateless (a device, a liveness latch and the DEVICE's index-table cache,
        // all three already shared). The cache being the device's is what keeps that true now that a compiler
        // carries one: a per-compiler cache would let this race split the dedup in two, and two instances of one
        // table would make M-R9's handle compare answer "different" for two pipelines that map every element
        // identically. A lock here would buy one avoided allocation, once, at the cost of putting a lock on the
        // path M-W8 says has none.
        [SupportedOSPlatform("macos")]
        internal void Configure(MetalHeadlessDiagnosticSettings settings, GpuEffectiveDiagnosticConfiguration effective, MetalMslCache? cache)
        {
            // Internal construction invariant. Device creation freezes shader settings once, before use.
            if (_shaders is not null) throw new InvalidOperationException("Shader settings were already frozen for this Metal device.");
            _shaders = new MetalShaderCompiler(_device.Handle, _device.Liveness, _device.IndexTables,
                cache, new SpirvCompileCache(settings.CompileCache, SpirvCompileCache.DefaultCapacity), effective);
        }

        MetalShaderCompiler Shaders =>
            _shaders ??= new MetalShaderCompiler(_device.Handle, _device.Liveness, _device.IndexTables);

        // The off-macOS refusal, as one sentence rather than as a silent null. A factory reached off macOS means
        // a consumer got hold of a device that cannot exist there, so the message says which of the two
        // impossible things happened rather than throwing with no context.
        internal static MetalBackendCreationPlatformException PlatformRefusalForTests(string what)
            => new(MetalBackendCreationRefusal.NativeResourceUnavailableOnPlatform, what + " cannot be created on the native Metal backend off macOS. Reaching this means a "
                + "MetalGpuDevice exists on a machine that has no Metal at all, which the provider's functional "
                + "probe refuses before creation.")
            {
                ResourceKind = what,
                RequiredOperatingSystem = "macOS",
            };

    }
}
