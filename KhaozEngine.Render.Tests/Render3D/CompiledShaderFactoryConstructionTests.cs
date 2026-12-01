using System;
using System.Collections.Generic;
using KhaozEngine.Diagnostics;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;
using KhaozEngine.Tests.Gpu;
using Xunit;
using RecordingDevice = KhaozEngine.Tests.Render2D.SpriteBatchMaskedTestRig.RecordingDevice;

namespace KhaozEngine.Tests.Render3D;

[Collection("GraphicsBackendGlobalState")]
public sealed class CompiledShaderFactoryConstructionTests
{
    const GpuBackendKind Backend = GpuBackendKind.VulkanNative;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SceneHostsRefuseLegacyFactoryWithoutLeakingResources(bool preview)
    {
        using var gpu = new FakeGpuDevice(Backend);
        var factory = new LegacyFactory(gpu.Factory);

        var refusal = Assert.Throws<GpuCompiledShaderUnsupportedException>(() => ConstructSceneHost(gpu, factory, preview));

        Assert.Equal(GpuCompiledShaderRefusal.CompiledProgramsUnavailable, refusal.Reason);
        Assert.Equal("post.palette", refusal.ProgramId);
        Assert.Equal("", refusal.Variant);
        Assert.Equal(typeof(LegacyFactory), refusal.FactoryType);
        AssertNoLiveResources((FakeGpuResourceFactory)gpu.Factory, factory);
    }

    [Fact]
    public void SnapshotReleasesPreparedShadersWhenTheFactoryRefusesALaterProgram()
    {
        using var gpu = new FakeGpuDevice(Backend);
        var factory = new CompiledFactory(gpu.Factory, refusedProgramId: "post.transitionCrossfade");

        var refusal = Assert.Throws<GpuCompiledShaderUnsupportedException>(() => ConstructSceneHost(gpu, factory, preview: false));

        Assert.Equal("post.transitionCrossfade", refusal.ProgramId);
        var handles = (FakeGpuResourceFactory)gpu.Factory;
        Assert.Contains(handles.ShaderSets, shaders => shaders.Program?.Id == "post.palette");
        AssertNoLiveResources(handles, factory);
    }

    [Fact]
    public void SnapshotAcceptsFactoryThatForwardsCompiledPrograms()
    {
        using var gpu = new FakeGpuDevice(Backend);
        var factory = new CompiledFactory(gpu.Factory);

        ConstructSceneHost(gpu, factory, preview: false);

        AssertNoLiveResources((FakeGpuResourceFactory)gpu.Factory, factory);
    }

    [Theory]
    [InlineData("effects.distortion")]
    [InlineData("decal.ground")]
    public void LateShaderRefusalReleasesResourcesAndLetsTheCallerAdjustShadowSettings(string program)
    {
        using var gpu = new FakeGpuDevice(Backend);
        var factory = new CompiledFactory(gpu.Factory, refusedProgramId: program);
        var shadows = new ShadowSettings { ShadowMapResolution = 256 };

        var refusal = Assert.Throws<GpuCompiledShaderUnsupportedException>(
            () => ConstructSceneHost(gpu, factory, preview: false, shadows));

        Assert.Equal(GpuCompiledShaderRefusal.CompiledProgramsUnavailable, refusal.Reason);
        Assert.Equal(program, refusal.ProgramId);
        Assert.Empty(refusal.Variant);
        var handles = (FakeGpuResourceFactory)gpu.Factory;
        Assert.Contains(handles.ShaderSets, shaders => shaders.Program?.Id == "post.palette");
        AssertNoLiveResources(handles, factory);

        shadows.ShadowMapResolution = 512;
        using var retry = new FakeGpuDevice(Backend);
        ConstructSceneHost(retry, new CompiledFactory(retry.Factory), preview: false, shadows);
        Assert.Equal(512, shadows.ShadowMapResolution);
        Assert.True(shadows.AtlasCommitted);
        Assert.Throws<InvalidOperationException>(() => shadows.ShadowMapResolution = 256);
    }

    [Fact]
    public void StandaloneEffectReleasesItsDefaultWhenAMotionProgramIsRefused()
    {
        using var gpu = new FakeGpuDevice(Backend);
        var factory = new CompiledFactory(gpu.Factory, refusedProgramId: "effects.beam-motion");
        using var device = new RecordingDevice(gpu, factory);
        using var retired = GpuRetireQueue.CreateFrameCounted(device, frameDelay: 1);

        var refusal = Assert.Throws<GpuCompiledShaderUnsupportedException>(
            () => new BeamRenderer(device, TemporalVisibilityLayoutTests.Layout(true, true), retired));

        Assert.Equal(GpuCompiledShaderRefusal.CompiledProgramsUnavailable, refusal.Reason);
        Assert.Equal("effects.beam-motion", refusal.ProgramId);
        Assert.Equal("visibility4", refusal.Variant);
        var handles = (FakeGpuResourceFactory)gpu.Factory;
        Assert.Contains(handles.ShaderSets, shaders => shaders.Program?.Id == "effects.beam");
        AssertNoLiveResources(handles, factory);
    }

    [Theory]
    [InlineData("particle", "effects.particle")]
    [InlineData("line", "effects.line")]
    [InlineData("fill", "effects.line")]
    [InlineData("depth-line", "effects.line")]
    [InlineData("billboard", "effects.billboard", true)]
    [InlineData("billboard", "effects.billboard", true, true)]
    [InlineData("distortion", "effects.distortion")]
    [InlineData("ground-decal", "decal.ground", true)]
    [InlineData("ground-decal", "decal.ground", true, true)]
    [InlineData("billboard", "effects.billboard", true, true, true)]
    [InlineData("distortion", "effects.distortion", false, false, true)]
    [InlineData("ground-decal", "decal.ground", true, false, true)]
    public void InitialEffectPipelineRefusalReleasesAllOwnedResources(
        string owner, string program, bool additive = false, bool borrowAtmosphere = false, bool refuseReadiness = false)
    {
        using var gpu = new FakeGpuDevice(Backend);
        var handles = (FakeGpuResourceFactory)gpu.Factory;
        var factory = new CompiledFactory(handles);
        using var device = new RecordingDevice(gpu, factory);
        using var retired = GpuRetireQueue.CreateFrameCounted(device, frameDelay: 1);
        using var atmosphere = borrowAtmosphere ? new AtmosphereBindings(device) : null;
        var refusal = new ShaderValidationException(ShaderValidationRefusal.BundleLayoutMismatch, "Pipeline refused.")
        { Label = program, Set = 0, Binding = 0 };
        Exception? RefusePipeline(GpuPipelineDescription d) => (d.ShaderSet as FakeShaderSet)?.Program?.Id == program
            && (!additive || d.BlendAttachments[0].Equals(GpuBlendAttachment.Additive)) ? refusal : null;
        if (refuseReadiness)
            handles.PipelineReadinessFailure = RefusePipeline;
        else
            handles.PipelineCreationFailure = RefusePipeline;

        var caught = Assert.Throws<ShaderValidationException>(() => ConstructEffect(owner, device, retired, atmosphere));

        Assert.Same(refusal, caught);
        Assert.Equal(ShaderValidationRefusal.BundleLayoutMismatch, caught.Reason);
        Assert.Equal(program, caught.Label);
        Assert.Equal(0, caught.Set);
        Assert.Equal(0, caught.Binding);
        Assert.NotEmpty(handles.Buffers);
        Assert.NotEmpty(factory.Layouts);
        Assert.Contains(handles.ShaderSets, set => set.Program?.Id == program);
        if (owner == "particle")
            Assert.Contains(handles.Textures, texture => texture.Width == 1 && texture.Height == 1);
        AssertNoLiveResources(handles, factory, atmosphere);

        handles.PipelineCreationFailure = null;
        handles.PipelineReadinessFailure = null;
        using (ConstructEffect(owner, device, retired, atmosphere))
            Assert.Contains(handles.Pipelines, p => !p.Disposed && p.Request?.Program?.Id == program);
        AssertNoLiveResources(handles, factory, atmosphere);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    public void ParticleRollbackPreservesTheRefusalAndReleasesTheOwnedResources(
        bool refuseSkyDisposal, bool refuseDrain, bool refuseTimestamp)
    {
        using var gpu = new FakeGpuDevice(Backend);
        var handles = (FakeGpuResourceFactory)gpu.Factory;
        var factory = new CompiledFactory(handles);
        using var device = new RecordingDevice(gpu, factory);
        using var retired = GpuRetireQueue.CreateFrameCounted(device, frameDelay: 1);
        var refusal = new ShaderValidationException(ShaderValidationRefusal.BundleLayoutMismatch, "Particle pipeline refused.")
        { Label = "effects.particle", Set = 0, Binding = 0 };
        var cleanupFailure = new InvalidOperationException();
        var clock = new CleanupClock(refuseTimestamp);
        using var logs = new LogManager(new LoggerOptions { Synchronous = true, Clock = clock });
        using var logScope = Log.Use(logs);
        FakeTexture? sky = null;
        handles.PipelineCreationFailure = d =>
        {
            if ((d.ShaderSet as FakeShaderSet)?.Program?.Id != refusal.Label) return null;

            sky = Assert.Single(handles.Textures, texture => texture.Format == GpuPixelFormat.R16G16B16A16Float);
            if (refuseSkyDisposal) sky.OnDispose = () => throw cleanupFailure;
            return refusal;
        };
        if (refuseDrain) gpu.OnWaitForIdle = () => throw cleanupFailure;

        try
        {
            var caught = Assert.Throws<ShaderValidationException>(() => ConstructEffect("particle", device, retired));
            Assert.Same(refusal, caught);
            Assert.Equal(ShaderValidationRefusal.BundleLayoutMismatch, caught.Reason);
            Assert.Equal("effects.particle", caught.Label);
            Assert.Equal(0, caught.Set);
            Assert.Equal(0, caught.Binding);
            Assert.NotNull(sky);
            Assert.Equal(!refuseSkyDisposal && !refuseDrain, sky.Disposed);
            if (refuseTimestamp) Assert.True(clock.TimestampRequested);
            gpu.OnWaitForIdle = null;
            sky.OnDispose = null;
            retired.FlushAll();
            AssertNoLiveResources(handles, factory);
        }
        finally
        {
            gpu.OnWaitForIdle = null;
            if (sky is { Disposed: false })
            {
                sky.OnDispose = null;
                sky.Dispose();
            }
        }
    }

    [Fact]
    public void ConstructionRetainsAnOwnerWithAnUnreleasedAtmosphereChild()
    {
        using var gpu = new FakeGpuDevice(Backend);
        var handles = (FakeGpuResourceFactory)gpu.Factory;
        handles.StrictBufferDisposal = true;
        using var construction = new ResourceConstruction();
        var atmosphere = construction.Own(new AtmosphereBindings(gpu));
        var sky = Assert.IsType<FakeTexture>(atmosphere.SkyView);
        var failure = new InvalidOperationException();
        sky.OnDispose = () => throw failure;

        Assert.Same(failure, Assert.Throws<InvalidOperationException>(atmosphere.Dispose));
        Assert.True(Assert.IsType<FakeBuffer>(atmosphere.Uniforms).Disposed);
        Assert.True(Assert.IsType<FakeSampler>(atmosphere.SkySampler).Disposed);

        construction.Dispose();
        Assert.False(sky.Disposed);
        sky.OnDispose = null;
        construction.Dispose();
        Assert.True(sky.Disposed);
        Assert.Null(Record.Exception(atmosphere.Dispose));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void ConstructionRollbackDefersFailedDrainsOnlyWithAQueue(bool drainSucceeds, bool hasQueue)
    {
        using var device = new OpenListTrackingGpuDevice { TrackTextureSetup = true };
        using var retired = GpuRetireQueue.Create(device, frameDelay: 1);
        using var construction = new ResourceConstruction(device.WaitForIdle,
            ConstructionRollback.ReleaseThrough(hasQueue ? retired : null));
        construction.Own(device.Factory.CreateTexture(GpuTextureDescription.Texture2D(
            1, 1, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.Sampled)));
        construction.Own(device.Factory.CreateTexture(GpuTextureDescription.Texture2D(
            1, 1, GpuPixelFormat.R32Float, GpuTextureUsage.Sampled)));
        var textures = device.PendingTextureSetup.ToArray();
        bool newerReleasedFirst = false;
        textures[0].OnDispose = () => newerReleasedFirst = textures[1].Disposed;
        if (!drainSucceeds) device.BeforeWaitForIdle = () => throw new InvalidOperationException();
        try
        {
            construction.Dispose();
            Assert.All(textures, texture => Assert.Equal(drainSucceeds || !hasQueue, texture.Disposed));
        }
        finally { device.BeforeWaitForIdle = null; }

        if (hasQueue) retired.FlushAll();
        Assert.All(textures, texture => Assert.True(texture.Disposed));
        Assert.True(newerReleasedFirst);
        if (drainSucceeds || hasQueue) Assert.False(device.SetupReferencedDisposedTexture);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ModelConstructionFailureDefersTexturesOnlyWithASharedQueue(bool hasSharedQueue)
    {
        using var device = new OpenListTrackingGpuDevice { TrackTextureSetup = true };
        using var retired = GpuRetireQueue.Create(device, frameDelay: 1);
        var refusal = new InvalidOperationException();
        device.Resources.CompiledShaderCreationFailure = program => program.Id == "model.rigid" ? refusal : null;
        device.BeforeWaitForIdle = () => throw new InvalidOperationException();
        var output = new GpuOutputDescription(null, GpuPixelFormat.R8G8B8A8UNorm);
        try
        {
            Assert.Same(refusal, Assert.Throws<InvalidOperationException>(() => hasSharedQueue
                ? new ModelRenderer(device, output, 64, 1, retired)
                : new ModelRenderer(device, output, 64, 1)));
        }
        finally { device.BeforeWaitForIdle = null; }

        var pending = device.PendingTextureSetup.ToArray();
        Assert.NotEmpty(pending);
        Assert.All(pending, texture => Assert.Equal(!hasSharedQueue, texture.Disposed));
        if (hasSharedQueue)
        {
            retired.FlushAll();
            Assert.False(device.SetupReferencedDisposedTexture);
        }
        Assert.All(pending, texture => Assert.True(texture.Disposed));
    }

    [Fact]
    public void FailedSceneConstructionReleasesModelRetiredAtTheRefusedDrain()
    {
        using var device = new OpenListTrackingGpuDevice { TrackTextureSetup = true };
        var refusal = new InvalidOperationException();
        var drainRefusal = new InvalidOperationException();
        FakeTexture? modelWhite = null;
        device.OnTextureUpload = (texture, data) =>
        {
            if (texture.Format == GpuPixelFormat.R8G8B8A8UNorm && data is [255, 255, 255, 255])
                modelWhite = device.PendingTextureSetup[^1];
        };
        device.Resources.CompiledShaderCreationFailure = program => program.Id == "model.rigid" ? refusal : null;
        device.BeforeWaitForIdle = () => throw drainRefusal;

        Assert.Same(refusal, Assert.Throws<InvalidOperationException>(() =>
            new Scene3D(device, new(null, GpuPixelFormat.R8G8B8A8UNorm))));
        Assert.True(Assert.IsType<FakeTexture>(modelWhite).Disposed);
    }

    sealed class CleanupClock(bool refuse) : IClock
    {
        internal bool TimestampRequested { get; private set; }

        public DateTimeOffset Now
        {
            get
            {
                TimestampRequested = true;
                if (refuse) throw new InvalidOperationException();
                return DateTimeOffset.UnixEpoch;
            }
        }
    }

    [Theory]
    [InlineData("beam")]
    [InlineData("textured-billboard")]
    [InlineData("trail")]
    [InlineData("overlay-mesh")]
    public void EffectLayoutRefusalReleasesResourcesBeforeTheFirstPipeline(string owner)
    {
        using var gpu = new FakeGpuDevice(Backend);
        var handles = (FakeGpuResourceFactory)gpu.Factory;
        var factory = new CompiledFactory(handles);
        using var device = new RecordingDevice(gpu, factory);
        using var retired = GpuRetireQueue.CreateFrameCounted(device, frameDelay: 1);
        var refusal = new InvalidOperationException();
        handles.ResourceLayoutCreationFailure = _ => refusal;

        Assert.Same(refusal, Assert.Throws<InvalidOperationException>(() => ConstructEffect(owner, device, retired)));
        Assert.NotEmpty(handles.ShaderSets);
        AssertNoLiveResources(handles, factory);

        handles.ResourceLayoutCreationFailure = null;
        using (ConstructEffect(owner, device, retired))
            Assert.Contains(handles.Pipelines, p => !p.Disposed);
        AssertNoLiveResources(handles, factory);
    }

    [Fact]
    public void OwnedAtmosphereReleasesItsUniformBufferIfSkyTextureCreationIsRefused()
    {
        using var gpu = new FakeGpuDevice(Backend);
        var handles = (FakeGpuResourceFactory)gpu.Factory;
        var factory = new CompiledFactory(handles);
        using var device = new RecordingDevice(gpu, factory);
        using var retired = GpuRetireQueue.CreateFrameCounted(device, frameDelay: 1);
        var refusal = new InvalidOperationException();
        handles.TextureCreationFailure = _ => refusal;

        Assert.Same(refusal, Assert.Throws<InvalidOperationException>(() => ConstructEffect("billboard", device, retired)));
        Assert.NotEmpty(handles.Buffers);
        AssertNoLiveResources(handles, factory);

        handles.TextureCreationFailure = null;
        using (ConstructEffect("billboard", device, retired))
            Assert.Contains(handles.Pipelines, p => !p.Disposed);
        AssertNoLiveResources(handles, factory);
    }

    [Fact]
    public void ParticlePipelineRefusalInSceneReleasesCompletedOwners()
    {
        using var gpu = new FakeGpuDevice(Backend);
        var handles = (FakeGpuResourceFactory)gpu.Factory;
        var factory = new CompiledFactory(handles);
        var refusal = new ShaderValidationException(ShaderValidationRefusal.BundleLayoutMismatch, "Particle pipeline refused.")
        { Label = "effects.particle", Set = 0, Binding = 0 };
        handles.PipelineCreationFailure = d => (d.ShaderSet as FakeShaderSet)?.Program?.Id == "effects.particle"
            ? refusal : null;

        Assert.Same(refusal, Assert.Throws<ShaderValidationException>(() => ConstructSceneHost(gpu, factory, preview: false)));
        Assert.Contains(handles.Pipelines, p => p.Request?.Program?.Id == "effects.beam");
        AssertNoLiveResources(handles, factory);
    }

    static IDisposable ConstructEffect(string owner, IGpuDevice device, GpuRetireQueue retired,
        AtmosphereBindings? atmosphere = null)
    {
        var screen = new GpuOutputDescription(null, GpuPixelFormat.R8G8B8A8UNorm);
        var scene = new GpuOutputDescription(GpuPixelFormat.D32FloatS8UInt, GpuPixelFormat.R16G16B16A16Float);
        return owner switch
        {
            "particle" => new ParticleRenderer(device, scene, retired),
            "line" => new LineRenderer(device, screen),
            "fill" => new FillRenderer(device, screen),
            "depth-line" => new DepthLineRenderer(device, scene),
            "billboard" => new BillboardRenderer(device, screen, atmosphere),
            "distortion" => new DistortionRenderer(device, retired),
            "ground-decal" => new GroundDecalRenderer(device, scene, retired, atmosphere),
            "beam" => new BeamRenderer(device, ModelTargets.Base, retired),
            "textured-billboard" => new TexturedBillboardRenderer(device, ModelTargets.Base, retired),
            "trail" => new TrailRenderer(device, ModelTargets.Base, retired),
            "overlay-mesh" => new OverlayMeshRenderer(device, ModelTargets.Base, retired),
            _ => throw new ArgumentOutOfRangeException(nameof(owner)),
        };
    }

    [Fact]
    public void LegacyFactoryRefusesCompiledComputeWithProgramAndFactoryIdentity()
    {
        using var gpu = new OpenListTrackingGpuDevice();
        IGpuResourceFactory factory = new LegacyFactory(gpu.Factory);
        GpuComputeProgram program = Render3DShaderBundle.GetCompute("ocean.row", "n64");

        var refusal = Assert.Throws<GpuCompiledShaderUnsupportedException>(() => factory.CreateComputeShader(program));

        Assert.Equal(GpuCompiledShaderRefusal.CompiledProgramsUnavailable, refusal.Reason);
        Assert.Equal("ocean.row", refusal.ProgramId);
        Assert.Equal("n64", refusal.Variant);
        Assert.Equal(typeof(LegacyFactory), refusal.FactoryType);
    }

    [Fact]
    public void FactoryThatForwardsCompiledComputeReturnsAUsableShader()
    {
        using var gpu = new OpenListTrackingGpuDevice();
        IGpuResourceFactory factory = new CompiledFactory(gpu.Factory);
        GpuComputeProgram program = Render3DShaderBundle.GetCompute("ocean.row", "n64");

        using IGpuComputeShader shader = factory.CreateComputeShader(program);

        Assert.Equal((32u, 1u, 1u), (shader.ThreadGroupSizeX, shader.ThreadGroupSizeY, shader.ThreadGroupSizeZ));
    }

    static void ConstructSceneHost(FakeGpuDevice gpu, IGpuResourceFactory factory, bool preview, ShadowSettings? shadows = null)
    {
        using var device = new RecordingDevice((IGpuDevice)gpu, factory);
        if (preview)
        {
            using var surface = new Render3DPreview(device, 8, 8, shadows);
            return;
        }
        using var backend = new BackendProviderScope(Backend, new FakeBackendProvider(Backend) { Device = device });
        using var env = new EnvScope(GpuBackendSelector.EnvVarName, "vulkan-native");
        Render3DSnapshot.CaptureSequence(8, 8, _ => { }, (_, _) => { }, frames: 1, onFrame: (_, _) => { }, warmupFrames: 1, shadows: shadows);
    }

    static void AssertNoLiveResources(FakeGpuResourceFactory handles, LegacyFactory factory, AtmosphereBindings? borrowed = null)
    {
        Assert.DoesNotContain(handles.Textures, texture => !texture.Disposed
            && !ReferenceEquals(texture, borrowed?.SkyView));
        Assert.DoesNotContain(handles.Framebuffers, framebuffer => !framebuffer.Disposed);
        Assert.DoesNotContain(handles.Buffers, buffer => !buffer.Disposed && !ReferenceEquals(buffer, borrowed?.Uniforms));
        Assert.DoesNotContain(handles.Samplers, sampler => !sampler.Disposed && !ReferenceEquals(sampler, borrowed?.SkySampler));
        if (borrowed is not null)
        {
            Assert.False(Assert.IsType<FakeTexture>(borrowed.SkyView).Disposed);
            Assert.False(Assert.IsType<FakeBuffer>(borrowed.Uniforms).Disposed);
            Assert.False(Assert.IsType<FakeSampler>(borrowed.SkySampler).Disposed);
        }
        Assert.DoesNotContain(handles.ResourceSets, set => !set.Disposed);
        Assert.DoesNotContain(handles.Pipelines, pipeline => !pipeline.Disposed);
        Assert.DoesNotContain(handles.ShaderSets, shaders => !shaders.Disposed);
        Assert.DoesNotContain(handles.CommandLists, commands => !commands.Disposed);
        Assert.DoesNotContain(factory.Layouts, layout => !layout.Disposed);
    }

    class LegacyFactory(IGpuResourceFactory inner) : IGpuResourceFactory
    {
        protected IGpuResourceFactory Inner => inner;
        internal List<FakeResourceLayout> Layouts { get; } = new();
        public IGpuBuffer CreateBuffer(in GpuBufferDescription d) => inner.CreateBuffer(d);
        public IGpuTexture CreateTexture(in GpuTextureDescription d) => inner.CreateTexture(d);
        public IGpuFramebuffer CreateFramebuffer(IGpuTexture? depth, params IGpuTexture[] colour) => inner.CreateFramebuffer(depth, colour);
        public IGpuSampler CreateSampler(in GpuSamplerDescription d) => inner.CreateSampler(d);
        public IGpuResourceLayout CreateResourceLayout(in GpuResourceLayoutDescription d)
        {
            var layout = (FakeResourceLayout)inner.CreateResourceLayout(d);
            Layouts.Add(layout);
            return layout;
        }
        public IGpuResourceSet CreateResourceSet(in GpuResourceSetDescription d) => inner.CreateResourceSet(d);
        public IGpuShaderSet CreateShadersFromSpirv(string vertGlsl, string fragGlsl) => inner.CreateShadersFromSpirv(vertGlsl, fragGlsl);
        public IGpuShaderSet CreateShadersFromSpirv(string vertGlsl, string fragGlsl, GpuShaderCompileOptions options) =>
            inner.CreateShadersFromSpirv(vertGlsl, fragGlsl, options);
        public IGpuComputeShader CreateComputeShaderFromSpirv(string computeGlsl) => inner.CreateComputeShaderFromSpirv(computeGlsl);
        public IGpuComputeShader CreateComputeShaderFromSpirv(string computeGlsl, GpuShaderCompileOptions options) =>
            inner.CreateComputeShaderFromSpirv(computeGlsl, options);
        public IGpuPipeline CreateGraphicsPipeline(in GpuPipelineDescription d) => inner.CreateGraphicsPipeline(d);
        public IGpuComputePipeline CreateComputePipeline(in GpuComputePipelineDescription d) => inner.CreateComputePipeline(d);
        public IGpuCommandList CreateCommandList() => inner.CreateCommandList();
        public IGpuFence CreateFence() => inner.CreateFence();
    }

    sealed class CompiledFactory(IGpuResourceFactory inner, string? refusedProgramId = null) : LegacyFactory(inner), IGpuResourceFactory
    {
        public IGpuShaderSet CreateShaders(GpuShaderProgram program) => program.Id == refusedProgramId
            ? ((IGpuResourceFactory)new LegacyFactory(Inner)).CreateShaders(program)
            : Inner.CreateShaders(program);
        public IGpuComputeShader CreateComputeShader(GpuComputeProgram program) => Inner.CreateComputeShader(program);
    }
}
