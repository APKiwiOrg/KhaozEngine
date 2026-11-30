using System;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using KhaozEngine.Diagnostics;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Tests.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public sealed class AmbientOcclusionLifecycleTests
{
    [Fact]
    public void CompiledHorizonAndCompositeDrawToTheirOwnAttachments()
    {
        const int width = 65, height = 49;
        using var rig = new HeadlessSceneRig();
        using var commands = new RecordingGpuCommandList(rig.Factory.CreateCommandList()) { Steps = [] };
        rig.Scene.Post.Quality.AntiAliasing = AntiAliasing.Off;
        rig.Scene.Post.AmbientOcclusion.Enabled = true;
        rig.Scene.Post.Quality.Shadows.Mode = ShadowMode.Blob;
        rig.Frame(width, height, scene => scene.AddShadowBlob(new ShadowBlob(Vector3.Zero, 0f, 1f)), commands);

        Assert.Equal(AmbientOcclusionStatus.Active, rig.Scene.EffectiveAmbientOcclusion);
        var (horizon, horizonSet) = FindDraw(commands, "ao.horizon", "AO.horizon");
        var loss = Assert.Single(horizon.Colour);
        Assert.Equal(GpuPixelFormat.R8UNorm, loss.Format);
        Assert.Equal((33u, 25u), (loss.Width, loss.Height));
        Assert.Null(horizon.Outputs.Depth);

        var (composite, compositeSet) = FindDraw(commands, "ao.composite", "AO.composite");
        var color = Assert.Single(composite.Colour);
        Assert.Equal(GpuPixelFormat.R16G16B16A16Float, color.Format);
        Assert.Equal(((uint)width, (uint)height), (color.Width, color.Height));
        Assert.NotNull(composite.Outputs.Depth);
        Assert.Same(rig.Device.PointSampler, horizonSet.Resources[3]);
        Assert.Same(rig.Device.PointSampler, compositeSet.Resources[3]);
        Assert.Same(loss, compositeSet.Resources[5]);
        var diffuse = horizonSet.Resources[2];
        Assert.Same(diffuse, compositeSet.Resources[2]);
        Assert.Contains(commands.FramebufferBindings.OfType<FakeFramebuffer>(), fb =>
            fb.Colour.Length == 4 && ReferenceEquals(fb.Colour[0], color) && ReferenceEquals(fb.Colour[3], diffuse));
        var (blob, _) = FindDraw(commands, "decal.ground", "GroundDecal", "ambient-blob");
        Assert.Collection(blob.Colour,
            attachment => Assert.Same(color, attachment),
            attachment => Assert.Same(diffuse, attachment));
        Assert.NotNull(blob.Outputs.Depth);
    }

    [Theory]
    [InlineData(null, "ground.tile-motion")]
    [InlineData(TileGroundAntiTiling.None, "ground.relief-motion")]
    [InlineData(TileGroundAntiTiling.Rotate, "ground.relief-hex-motion")]
    public void TileDrawBindsItsMaterialAndMotionSetsWithVisibilityAndAmbient(
        TileGroundAntiTiling? relief, string programId)
    {
        using var rig = new HeadlessSceneRig(requestLitVisibility: true);
        using var commands = new RecordingGpuCommandList(rig.Factory.CreateCommandList())
        {
            CaptureBindings = true,
            Steps = [],
        };
        rig.Scene.Post.Quality.AntiAliasing = AntiAliasing.Off;
        rig.Scene.ForceTemporalForTests = true;
        rig.Scene.Post.AmbientOcclusion.Enabled = true;

        var layers = GroundLayerImages.FlatGroundLayers(4);
        if (relief is { } tiling)
        {
            layers[0].NormalMapped = true;
            layers[0].SurfaceRgba = [128, 128, 255, 128];
            layers[0].AntiTiling = tiling;
        }
        int setStart = rig.Factory.ResourceSets.Count;
        var material = rig.Scene.LoadTileGroundMaterial(4, 4, layers, 1, 1);
        var materialSet = Assert.Single(rig.Factory.ResourceSets.Skip(setStart), set =>
            Assert.IsType<FakeResourceLayout>(set.Layout).Description.Elements
                .Any(element => element.Name == "SurfaceArray") == relief.HasValue);
        var mesh = rig.Scene.LoadMesh(GroundLayerImages.FlatTileMesh(), material);

        rig.Frame(scene => scene.Draw(mesh, Matrix4x4.Identity), commands);

        Assert.Equal(AmbientOcclusionStatus.Active, rig.Scene.EffectiveAmbientOcclusion);
        var draw = Assert.Single(commands.Bindings, binding => binding.Pipeline is FakePipeline
        {
            Request.Program.Id: "ground.tile-motion" or "ground.relief-motion" or "ground.relief-hex-motion"
        });
        var request = Assert.IsType<FakeGraphicsPipelineRequest>(Assert.IsType<FakePipeline>(draw.Pipeline).Request);
        Assert.Equal(programId + "/visibility4-ambient5", request.ProgramId);
        var step = Assert.Single(commands.Steps, step => ReferenceEquals(step.Pipeline, draw.Pipeline));
        var framebuffer = Assert.IsType<FakeFramebuffer>(step.Framebuffer);
        Assert.Equal(6, framebuffer.Colour.Length);
        Assert.Equal(request.Description.Outputs.Colour, framebuffer.Outputs.Colour);
        Assert.Same(rig.Scene.AmbientDiffuseTargetForTests, framebuffer.Colour[5]);
        Assert.Same(materialSet, draw.Sets[1].Set);
        Assert.Same(materialSet.Layout, request.Description.ResourceLayouts[1]);
        Assert.Same(rig.Scene.MotionResourcesForTests!.FrameSet, draw.Sets[2].Set);
    }

    [Theory]
    [InlineData("model.skinned-dissolve", "ambient3", null, true, false)]
    [InlineData("ground.tile", "ambient3", null, true, false)]
    [InlineData("ground.relief", "ambient3", null, true, false)]
    [InlineData("ground.relief-hex", "ambient3", null, true, false)]
    [InlineData("ao.composite", "", null, false, false)]
    [InlineData("decal.ground", "ambient-blob", null, false, false)]
    [InlineData("ao.composite", "", "ao.horizon", false, false)]
    [InlineData("decal.ground", "ambient-blob", "ao.composite", false, false)]
    [InlineData("decal.ground", "ambient-blob", null, true, false)]
    [InlineData("decal.ground", "ambient-blob", null, true, true)]
    public void AoPipelineRefusalFreesTheCandidateAndAllowsAnOrdinaryFrameBeforeRetry(
        string id, string variant, string? refusedDisposal, bool refuseReadiness, bool refuseLogging)
    {
        using var rig = new HeadlessSceneRig();
        var factory = rig.Factory;
        using var commands = new RecordingGpuCommandList(factory.CreateCommandList()) { Steps = [] };
        rig.Scene.Post.Quality.AntiAliasing = AntiAliasing.Off;
        Action<Scene3D>? draw = null;
        bool ground = id.StartsWith("ground.", StringComparison.Ordinal);
        if (ground)
        {
            var layers = GroundLayerImages.FlatGroundLayers(4);
            if (id == "ground.relief") layers[0].FeatherBreakup = 0.5f;
            if (id == "ground.relief-hex") layers[0].AntiTiling = TileGroundAntiTiling.Rotate;
            var material = rig.Scene.LoadTileGroundMaterial(4, 4, layers);
            var mesh = rig.Scene.LoadMesh(GroundLayerImages.FlatTileMesh(), material);
            draw = scene => scene.Draw(mesh, Matrix4x4.Identity);
            commands.CaptureBindings = true;
        }
        rig.Frame(draw, commands);
        var ordinaryGround = ground ? BoundTile(commands, id) : null;
        var ordinaryTarget = Assert.IsType<FakeFramebuffer>(commands.Steps![^1].Framebuffer);
        var failure = new ShaderValidationException(ShaderValidationRefusal.BundleLayoutMismatch,
            "The fake refused the AO pipeline layout.") { Label = id, Set = 0, Binding = 5 };
        int textures = factory.Textures.Count, sets = factory.ResourceSets.Count, buffers = factory.Buffers.Count;
        int framebuffers = factory.Framebuffers.Count, shaders = factory.ShaderSets.Count;
        int pipelines = factory.Pipelines.Count;
        FakePipeline? cleanupPipeline = null;
        var clock = new RefusalClock();
        Exception? RefusePipeline(GpuPipelineDescription description)
        {
            if (description.ShaderSet is not FakeShaderSet { Program: { } program } ||
                program.Id != id || program.Variant != variant)
                return null;
            if (refusedDisposal is not null)
            {
                cleanupPipeline = Assert.Single(factory.Pipelines.Skip(pipelines), p => p.Request?.ProgramId == refusedDisposal);
                cleanupPipeline.OnDispose = () => ThrowPipelineDisposalFailure(new InvalidOperationException());
            }
            clock.RefuseTimestamp = refuseLogging;
            return failure;
        }
        if (refuseReadiness) factory.PipelineReadinessFailure = RefusePipeline;
        else factory.PipelineCreationFailure = RefusePipeline;

        rig.Scene.Post.AmbientOcclusion.Enabled = true;
        commands.Clear();
        commands.Steps = [];
        using (var logs = new LogManager(new LoggerOptions { Synchronous = true, Clock = clock }))
        using (Log.Use(logs))
            rig.Frame(draw, commands);
        Assert.Equal(AmbientOcclusionStatus.ResourceUnavailable, rig.Scene.EffectiveAmbientOcclusion);
        Assert.Same(failure, rig.Scene.AmbientOcclusionFailure);
        if (refuseLogging) Assert.True(clock.TimestampRefused);
        if (refuseReadiness)
            Assert.True(Assert.Single(factory.Pipelines.Skip(pipelines),
                pipeline => pipeline.Request?.Program is { } program && program.Id == id && program.Variant == variant).Disposed);
        Assert.Equal(0, rig.Scene.AmbientOcclusionTextureBytes);
        Assert.NotEmpty(factory.Textures.Skip(textures));
        Assert.NotEmpty(factory.Buffers.Skip(buffers));
        Assert.NotEmpty(factory.Framebuffers.Skip(framebuffers));
        Assert.NotEmpty(factory.ResourceSets.Skip(sets));
        Assert.NotEmpty(factory.ShaderSets.Skip(shaders));
        Assert.All(factory.Textures.Skip(textures), texture => Assert.True(texture.Disposed));
        Assert.All(factory.ResourceSets.Skip(sets), set =>
        {
            Assert.True(set.Disposed);
            Assert.True(Assert.IsType<FakeResourceLayout>(set.Layout).Disposed);
        });
        Assert.All(factory.Buffers.Skip(buffers), buffer => Assert.True(buffer.Disposed));
        Assert.All(factory.Framebuffers.Skip(framebuffers), fb => Assert.True(fb.Disposed));
        var candidateShaders = factory.ShaderSets.Skip(shaders).ToArray();
        FakeShaderSet? retiredBlob = (id.StartsWith("model.", StringComparison.Ordinal) || ground)
            ? Assert.Single(candidateShaders, shader => shader.Program is { Id: "decal.ground", Variant: "ambient-blob" })
            : null;
        Assert.All(candidateShaders, shader => Assert.Equal(!ReferenceEquals(shader, retiredBlob), shader.Disposed));
        var aoPipelines = factory.Pipelines.Skip(pipelines).Where(p =>
            p.Request?.ProgramId is "ao.horizon" or "ao.composite").ToArray();
        Assert.Contains(aoPipelines, pipeline => pipeline.Request?.ProgramId == "ao.horizon");
        Assert.All(aoPipelines, pipeline => Assert.Equal(!ReferenceEquals(pipeline, cleanupPipeline), pipeline.Disposed));
        if (refusedDisposal is not null)
        {
            Assert.NotNull(cleanupPipeline);
            cleanupPipeline.OnDispose = null;
            cleanupPipeline.Dispose();
        }
        Assert.NotEmpty(commands.Steps);
        Assert.Same(ordinaryTarget, commands.Steps[^1].Framebuffer);
        Assert.False(ordinaryTarget.Disposed);
        if (ordinaryGround is not null)
        {
            Assert.Same(ordinaryGround, BoundTile(commands, id));
            Assert.False(ordinaryGround.Disposed);
        }

        factory.PipelineCreationFailure = null;
        factory.PipelineReadinessFailure = null;
        rig.Frame();
        Assert.Equal(AmbientOcclusionStatus.ResourceUnavailable, rig.Scene.EffectiveAmbientOcclusion);
        rig.Scene.Post.AmbientOcclusion.Enabled = false;
        rig.Frame();
        rig.Scene.Post.AmbientOcclusion.Enabled = true;
        commands.Clear();
        rig.Frame(draw, commands);
        Assert.Equal(AmbientOcclusionStatus.Active, rig.Scene.EffectiveAmbientOcclusion);
        Assert.Null(rig.Scene.AmbientOcclusionFailure);
        if (ordinaryGround is not null)
            Assert.True(BoundTile(commands, id + "/ambient3").DeviceReady);
        if (retiredBlob is not null) Assert.True(retiredBlob.Disposed);
    }

    static FakePipeline BoundTile(RecordingGpuCommandList commands, string program) =>
        Assert.Single(commands.Bindings.Select(draw => draw.Pipeline).OfType<FakePipeline>(),
            pipeline => pipeline.Request?.ProgramId == program);

    sealed class RefusalClock : IClock
    {
        internal bool RefuseTimestamp { get; set; }
        internal bool TimestampRefused { get; private set; }

        public DateTimeOffset Now
        {
            get
            {
                if (!RefuseTimestamp) return DateTimeOffset.UnixEpoch;
                TimestampRefused = true;
                throw new InvalidOperationException();
            }
        }
    }

    [Fact]
    public void PublishedAoRetirementReportsTheOriginalChildFailureAndReleasesItsSiblings()
    {
        using var rig = new HeadlessSceneRig();
        var factory = rig.Factory;
        rig.Scene.Post.Quality.AntiAliasing = AntiAliasing.Off;
        rig.Frame();
        int textureStart = factory.Textures.Count, setStart = factory.ResourceSets.Count;
        int bufferStart = factory.Buffers.Count, framebufferStart = factory.Framebuffers.Count;

        rig.Scene.Post.AmbientOcclusion.Enabled = true;
        rig.Frame();
        Assert.Equal(AmbientOcclusionStatus.Active, rig.Scene.EffectiveAmbientOcclusion);
        var textures = factory.Textures.Skip(textureStart).ToArray();
        var sets = factory.ResourceSets.Skip(setStart).ToArray();
        var buffers = factory.Buffers.Skip(bufferStart).ToArray();
        var framebuffers = factory.Framebuffers.Skip(framebufferStart).ToArray();
        var shaders = factory.ShaderSets.Where(s => s.Program?.Id is "ao.horizon" or "ao.composite").ToArray();
        var horizon = Assert.Single(factory.Pipelines, p => p.Request?.ProgramId == "ao.horizon");
        var composite = Assert.Single(factory.Pipelines, p => p.Request?.ProgramId == "ao.composite");
        var blob = Assert.Single(factory.Pipelines, p => p.Request?.ProgramId == "decal.ground/ambient-blob");
        var failure = new InvalidOperationException();
        composite.OnDispose = () => ThrowPipelineDisposalFailure(failure);

        try
        {
            rig.Scene.Post.AmbientOcclusion.Enabled = false;
            rig.Frame();
            Assert.Equal(AmbientOcclusionStatus.Disabled, rig.Scene.EffectiveAmbientOcclusion);
            Assert.False(horizon.Disposed);
            for (int boundary = 1; boundary < GpuRetireQueue.DefaultFrameDelay; boundary++) rig.Frame();

            var caught = Assert.Throws<InvalidOperationException>(rig.Scene.Begin);
            Assert.Same(failure, caught);
            Assert.Contains(nameof(ThrowPipelineDisposalFailure), caught.StackTrace);
            Assert.False(composite.Disposed);
            Assert.True(horizon.Disposed);
            Assert.True(blob.Disposed);
            Assert.NotEmpty(textures);
            Assert.NotEmpty(sets);
            Assert.NotEmpty(buffers);
            Assert.NotEmpty(framebuffers);
            Assert.NotEmpty(shaders);
            Assert.All(textures, texture => Assert.True(texture.Disposed));
            Assert.All(sets, set =>
            {
                Assert.True(set.Disposed);
                Assert.True(Assert.IsType<FakeResourceLayout>(set.Layout).Disposed);
            });
            Assert.All(buffers, buffer => Assert.True(buffer.Disposed));
            Assert.All(framebuffers, framebuffer => Assert.True(framebuffer.Disposed));
            Assert.All(shaders, shader => Assert.True(shader.Disposed));
            rig.Frame();
            Assert.Null(rig.Scene.AmbientOcclusionFailure);
        }
        finally
        {
            composite.OnDispose = null;
            if (!composite.Disposed) composite.Dispose();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void ThrowPipelineDisposalFailure(InvalidOperationException failure) => throw failure;

    static (FakeFramebuffer Target, FakeResourceSet Set) FindDraw(
        RecordingGpuCommandList commands, string id, string layoutId, string variant = "")
    {
        var draw = Assert.Single(commands.Steps!, step =>
            step.Pipeline is FakePipeline { Request: { Program: { } program } }
            && program.Id == id && program.Variant == variant);
        var pipeline = Assert.IsType<FakePipeline>(draw.Pipeline).Request!.Value.Description;
        var bound = Assert.IsType<FakeResourceSet>(draw.Set0);
        var layout = Assert.IsType<FakeResourceLayout>(Assert.Single(pipeline.ResourceLayouts));
        Assert.Same(layout, bound.Layout);
        Assert.Equal(VulkanDescriptorLimitTests.ShippedLayouts[layoutId].Elements, layout.Description.Elements);
        return (Assert.IsType<FakeFramebuffer>(draw.Framebuffer), bound);
    }

    [Fact]
    public void NativeTemporalRetainsItsBaseAttachmentsWhenAoHasNoSpareSlot()
    {
        using var rig = new HeadlessSceneRig(GpuBackendKind.VulkanNative, maxColorAttachments: 5);
        rig.Scene.Post.Quality.AntiAliasing = AntiAliasing.Temporal;
        rig.Scene.Post.AmbientOcclusion.Enabled = true;
        rig.Frame();

        Assert.Equal(AmbientOcclusionStatus.InsufficientColorAttachments, rig.Scene.EffectiveAmbientOcclusion);
        Assert.NotNull(rig.Scene.ResolvedVisibilityTarget);
        Assert.True(rig.Scene.ResolvedLastRenderForTests);
        Assert.Equal(0, rig.Scene.AmbientOcclusionTextureBytes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FailedReplacementKeepsTheAoTargetsUntilAnOrdinaryOutputIsReady(bool foliage)
    {
        using var rig = new HeadlessSceneRig();
        rig.Scene.Post.AmbientOcclusion.Enabled = true;
        rig.Frame();
        long activeBytes = rig.Scene.AmbientOcclusionTextureBytes;
        Assert.True(activeBytes > 0);

        var failure = new InvalidOperationException("Pipeline creation refused.");
        rig.Factory.PipelineCreationFailure = description =>
            description.ShaderSet is FakeShaderSet shader &&
            (foliage ? shader.VertexGlsl == ShaderSources.FoliageVert : shader.Program?.Id == "model.rigid")
                ? failure : null;
        rig.Scene.Post.AmbientOcclusion.Enabled = false;
        rig.Scene.Begin();
        Assert.Same(failure, Assert.Throws<InvalidOperationException>(() =>
            rig.Scene.PrepareFrame(HeadlessSceneRig.Width, HeadlessSceneRig.Height)));
        Assert.Equal(activeBytes, rig.Scene.AmbientOcclusionTextureBytes);

        rig.Factory.PipelineCreationFailure = null;
        rig.Frame();
        Assert.Equal(AmbientOcclusionStatus.Disabled, rig.Scene.EffectiveAmbientOcclusion);
        Assert.Equal(0, rig.Scene.AmbientOcclusionTextureBytes);
    }

    [Fact]
    public void RetryAfterAaLayoutRefusalBindsTheNewOpaqueOutputs()
    {
        using var rig = new HeadlessSceneRig();
        rig.Scene.Post.Quality.AntiAliasing = AntiAliasing.Temporal;
        rig.Scene.Post.AmbientOcclusion.Enabled = true;
        rig.Frame();
        Assert.Equal(AmbientOcclusionStatus.Active, rig.Scene.EffectiveAmbientOcclusion);

        var failure = new InvalidOperationException("Pipeline creation refused.");
        rig.Factory.PipelineCreationFailure = description =>
            description.ShaderSet is FakeShaderSet { Program.Id: "model.rigid" } ? failure : null;
        rig.Scene.Post.Quality.AntiAliasing = AntiAliasing.Off;
        rig.Scene.Begin();
        Assert.Same(failure, Assert.Throws<InvalidOperationException>(() =>
            rig.Scene.PrepareFrame(HeadlessSceneRig.Width, HeadlessSceneRig.Height)));

        rig.Factory.PipelineCreationFailure = null;
        using var commands = (NullGpuCommandList)rig.Factory.CreateCommandList();
        int opaqueOutputs = 0;
        commands.PipelineBinding = pipeline =>
        {
            if (pipeline is FakePipeline { Request: { } request } &&
                request.ProgramId == "model.rigid/ambient3")
                opaqueOutputs = request.Description.Outputs.Colour.Length;
        };
        rig.Frame(commands: commands);
        Assert.Equal(4, opaqueOutputs);
        Assert.Equal(AmbientOcclusionStatus.Active, rig.Scene.EffectiveAmbientOcclusion);
        Assert.False(rig.Scene.ResolvedLastRenderForTests);
    }

}
