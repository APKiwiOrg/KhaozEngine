using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;
using KhaozEngine.Tests.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public sealed class OutlinePipelineLifecycleTests
{
    static readonly GpuOutputDescription CompositeOutputs = new(null, GpuPixelFormat.R8G8B8A8UNorm);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InitialPipelineReadinessRefusalReleasesTheUnpublishedGraph(bool silhouette)
    {
        using var device = new FakeGpuDevice();
        using var retired = GpuRetireQueue.CreateFrameCounted(device, frameDelay: 1);
        var factory = (FakeGpuResourceFactory)device.Factory;
        var failure = new InvalidOperationException();
        factory.PipelineReadinessFailure = _ => failure;

        Assert.Same(failure, Assert.Throws<InvalidOperationException>(() => Construct(device, retired, silhouette)));
        Assert.All(factory.ShaderSets, shaders => Assert.True(shaders.Disposed));
        Assert.True(Assert.Single(factory.Pipelines).Disposed);
        Assert.All(factory.ResourceSets, set => Assert.True(set.Disposed));
        Assert.All(factory.Textures, texture => Assert.True(texture.Disposed));

        factory.PipelineReadinessFailure = null;
        using var renderer = Construct(device, retired, silhouette);
        Assert.True(Assert.Single(factory.Pipelines, pipeline => !pipeline.Disposed).DeviceReady);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PartialConstructionReleasesEarlierShaderSets(bool silhouette)
    {
        using var device = new FakeGpuDevice();
        using var retired = GpuRetireQueue.CreateFrameCounted(device, frameDelay: 1);
        var factory = (FakeGpuResourceFactory)device.Factory;
        if (silhouette)
            factory.ResourceLayoutCreationFailure = _ => new InvalidOperationException();
        else
            factory.ThrowOnShaderCreate = 4;

        Assert.Throws<InvalidOperationException>(() => Construct(device, retired, silhouette));
        Assert.NotEmpty(factory.ShaderSets);
        Assert.All(factory.ShaderSets, shaders => Assert.True(shaders.Disposed));

        factory.ResourceLayoutCreationFailure = null;
        factory.ThrowOnShaderCreate = 0;
        using var renderer = Construct(device, retired, silhouette);
        Assert.True(Assert.Single(factory.Pipelines).DeviceReady);
    }

    [Theory]
    [InlineData("outline.silhouette")]
    [InlineData("effects.beam")]
    [InlineData("effects.overlay-mesh")]
    [InlineData("effects.textured-billboard")]
    [InlineData("effects.trail")]
    public void RefusedEffectVariantConstructionDefersTheEarlierShaderRelease(string programId)
    {
        using var device = new FakeGpuDevice();
        var factory = (FakeGpuResourceFactory)device.Factory;
        using var retired = GpuRetireQueue.CreateFrameCounted(device, frameDelay: 1);
        var outputs = OutlineShaderFixtures.SilhouetteOutputs(motion: true, visibility: true);
        var refusal = new InvalidOperationException();
        string motionId = programId + "-motion";
        factory.CompiledShaderCreationFailure = program =>
        {
            if ((program.Id, program.Variant) != (motionId, "visibility4")) return null;
            var ordinary = Assert.Single(factory.ShaderSets);
            Assert.Equal(programId, ordinary.Program?.Id);
            ordinary.OnDispose = () =>
            {
                ordinary.OnDispose = null;
                throw new InvalidOperationException();
            };
            return refusal;
        };

        IDisposable ConstructEffect() => programId switch
        {
            "outline.silhouette" => new SilhouetteRenderer(device, outputs, retired),
            "effects.beam" => new BeamRenderer(device, outputs, retired),
            "effects.overlay-mesh" => new OverlayMeshRenderer(device, outputs, retired),
            "effects.textured-billboard" => new TexturedBillboardRenderer(device, outputs, retired),
            "effects.trail" => new TrailRenderer(device, outputs, retired),
            _ => throw new ArgumentOutOfRangeException(nameof(programId)),
        };
        Assert.Same(refusal, Assert.Throws<InvalidOperationException>(ConstructEffect));
        var refusedOrdinary = Assert.Single(factory.ShaderSets);
        Assert.False(refusedOrdinary.Disposed);
        retired.FlushAll();
        Assert.True(refusedOrdinary.Disposed);

        factory.CompiledShaderCreationFailure = null;
        using var renderer = ConstructEffect();
        Assert.Contains(factory.Pipelines, pipeline => pipeline.DeviceReady && !pipeline.Disposed
            && pipeline.Request?.ProgramId == motionId + "/visibility4");
        if (renderer is SilhouetteRenderer silhouette)
        {
            var live = Assert.IsType<FakePipeline>(DrawSilhouette(silhouette, factory));
            Assert.True(live.DeviceReady);
            Assert.Equal(motionId + "/visibility4", live.Request?.ProgramId);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARefusedSilhouetteReplacementLeavesTheWorkingDrawAndDefersTheCandidate(bool visibility)
    {
        using var device = new FakeGpuDevice();
        var factory = (FakeGpuResourceFactory)device.Factory;
        using var retired = GpuRetireQueue.CreateFrameCounted(device, frameDelay: 1);
        using var renderer = new SilhouetteRenderer(device, OutlineShaderFixtures.SilhouetteOutputs(false, false), retired);
        var working = Assert.Single(factory.Pipelines);
        var retainedShaders = Assert.IsType<FakeShaderSet>(working.Request!.Value.Description.ShaderSet);
        var outputs = OutlineShaderFixtures.SilhouetteOutputs(true, visibility);
        FakePipeline? candidate = null;
        var failure = new InvalidOperationException();
        factory.PipelineReadinessFailure = description =>
        {
            candidate = Assert.Single(factory.Pipelines,
                pipeline => ReferenceEquals(pipeline.Request?.Description.ShaderSet, description.ShaderSet));
            candidate.OnDispose = () => throw new InvalidOperationException();
            return failure;
        };

        Assert.Same(failure, Assert.Throws<InvalidOperationException>(() => renderer.SetOutputs(outputs, retired)));
        var refused = Assert.IsType<FakePipeline>(candidate);
        var refusedShaders = Assert.IsType<FakeShaderSet>(refused.Request!.Value.Description.ShaderSet);
        Assert.False(working.Disposed);
        Assert.False(retainedShaders.Disposed);
        Assert.False(refusedShaders.Disposed);
        Assert.Same(working, DrawSilhouette(renderer, factory));

        factory.PipelineReadinessFailure = null;
        renderer.SetOutputs(outputs, retired);
        var replacement = Assert.IsType<FakePipeline>(DrawSilhouette(renderer, factory));
        Assert.True(replacement.DeviceReady);
        Assert.NotSame(refusedShaders, replacement.Request!.Value.Description.ShaderSet);

        refused.OnDispose = null;
        refusedShaders.OnDispose = () => Assert.True(refused.Disposed);
        retired.FlushAll();
        Assert.True(refused.Disposed);
        Assert.True(refusedShaders.Disposed);
        Assert.True(working.Disposed);
        Assert.False(replacement.Disposed);
    }

    [Fact]
    public void RefusedMaskReplacementKeepsWorkingDrawsAndDefersCandidateCleanup()
    {
        using var rig = new MaskRig();
        using var replacementResources = new RenderResources(rig.Device, 64, 64, hdrColor: false);
        replacementResources.EnsurePings(false);
        Assert.NotEqual(rig.Resources.Generation, replacementResources.Generation);
        var working = rig.Draw(rig.Resources);
        var eager = rig.Factory.ShaderSets.ToArray();
        FakePipeline? refusedPipeline = null;
        FakeFramebuffer? refusedFramebuffer = null;
        var refusal = new InvalidOperationException();
        rig.Factory.PipelineReadinessFailure = description =>
        {
            if ((description.ShaderSet as FakeShaderSet)?.Program?.Id != "outline.skinned-visible") return null;
            var candidate = Assert.Single(rig.Factory.Pipelines, pipeline =>
                !pipeline.DeviceReady && pipeline.Request?.ProgramId == "outline.skinned-visible");
            refusedPipeline = candidate;
            refusedFramebuffer = rig.Factory.Framebuffers.Last(frame => frame.Colour is [_, _]);
            candidate.OnDispose = () =>
            {
                candidate.OnDispose = null;
                throw new InvalidOperationException();
            };
            refusedFramebuffer.OnDispose = () => Assert.True(candidate.Disposed);
            return refusal;
        };

        Assert.Same(refusal, Assert.Throws<InvalidOperationException>(() => rig.Draw(replacementResources)));
        var failed = Assert.IsType<FakePipeline>(refusedPipeline);
        var framebuffer = Assert.IsType<FakeFramebuffer>(refusedFramebuffer);
        var candidateDepth = Assert.IsType<FakeTexture>(framebuffer.Colour[1]);
        Assert.False(failed.Disposed);
        Assert.False(framebuffer.Disposed);
        Assert.False(candidateDepth.Disposed);

        rig.Factory.PipelineReadinessFailure = null;
        var retained = rig.Draw(rig.Resources);
        Assert.Equal(working.Pipelines, retained.Pipelines);
        Assert.All(retained.Pipelines, pipeline => Assert.False(pipeline.Disposed));
        Assert.Same(working.Composite, retained.Composite);
        Assert.False(retained.Composite.Disposed);
        Assert.Same(working.Coverage, retained.Coverage);
        Assert.False(retained.Coverage.Disposed);
        Assert.All(eager, set => Assert.False(set.Disposed));

        rig.Retired.FlushAll();
        Assert.True(failed.Disposed);
        Assert.True(framebuffer.Disposed);
        Assert.True(candidateDepth.Disposed);
        Assert.All(working.Pipelines, pipeline => Assert.False(pipeline.Disposed));
        Assert.False(working.Composite.Disposed);
        Assert.False(working.Coverage.Disposed);

        var replacement = rig.Draw(replacementResources);
        Assert.All(replacement.Pipelines, pipeline =>
        {
            Assert.True(pipeline.DeviceReady);
            Assert.DoesNotContain(pipeline, working.Pipelines);
        });
        Assert.NotSame(working.Composite, replacement.Composite);
        Assert.NotSame(working.Coverage, replacement.Coverage);

        rig.Retired.FlushAll();
        Assert.All(working.Pipelines, pipeline => Assert.True(pipeline.Disposed));
        Assert.True(working.Composite.Disposed);
        Assert.True(working.Coverage.Disposed);
        Assert.All(replacement.Pipelines, pipeline => Assert.False(pipeline.Disposed));
        Assert.False(replacement.Composite.Disposed);
        Assert.False(replacement.Coverage.Disposed);
        Assert.All(eager, set => Assert.False(set.Disposed));
    }

    [Theory]
    [InlineData("composite")]
    [InlineData("pulled pipeline")]
    [InlineData("mask texture")]
    public void MaskTeardownRetryReleasesTheRefusedResource(string handle)
    {
        using var rig = new MaskRig();
        var working = rig.Draw(rig.Resources);
        rig.Renderer.ReserveCoverage(1);
        var pulled = Assert.Single(rig.Factory.Pipelines, pipeline =>
            pipeline.Request?.VertexGlsl == ShaderSources.CoverageOutlineVert
            && pipeline.Request?.FragmentGlsl == ShaderSources.TargetOutlineVisibleMaskFrag);
        var refusal = new InvalidOperationException();
        (Action<Action?> Install, Func<bool> IsDisposed) selected = handle switch
        {
            "composite" => (action => working.Composite.OnDispose = action, () => working.Composite.Disposed),
            "pulled pipeline" => (action => pulled.OnDispose = action, () => pulled.Disposed),
            "mask texture" => (action => working.Coverage.OnDispose = action, () => working.Coverage.Disposed),
            _ => throw new ArgumentOutOfRangeException(nameof(handle)),
        };
        selected.Install(() =>
        {
            selected.Install(null);
            throw refusal;
        });

        Assert.Same(refusal, Assert.Throws<InvalidOperationException>(rig.DisposeRenderer));
        Assert.False(selected.IsDisposed());
        if (handle != "composite")
        {
            Assert.True(working.Composite.Disposed);
            working.Composite.OnDispose = () => Assert.Fail("The released composite set was retained for retry.");
        }

        rig.DisposeRenderer();
        Assert.True(selected.IsDisposed());
        Assert.True(working.Composite.Disposed);
        Assert.True(pulled.Disposed);
        Assert.True(working.Coverage.Disposed);
        Assert.All(working.Pipelines, pipeline => Assert.True(pipeline.Disposed));
    }

    sealed class MaskRig : IDisposable
    {
        readonly IGpuTexture _output;
        readonly IGpuFramebuffer _target;
        readonly IGpuBuffer _vertices;
        readonly IGpuBuffer _indices;
        bool _rendererDisposed;

        internal MaskRig()
        {
            Device = new CoveragePublicationDevice();
            Factory = Device.Resources;
            Retired = GpuRetireQueue.CreateFrameCounted(Device, frameDelay: 1);
            Resources = new RenderResources(Device, 64, 64, hdrColor: false);
            _output = Factory.CreateTexture(GpuTextureDescription.Texture2D(
                64, 64, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget));
            _target = Factory.CreateFramebuffer(null, _output);
            Renderer = new TargetOutlineRenderer(Device, _target.Outputs, Retired);
            _vertices = Factory.CreateBuffer(new GpuBufferDescription(
                3 * ModelVertex.SizeInBytes, GpuBufferUsage.VertexBuffer));
            _indices = Factory.CreateBuffer(new GpuBufferDescription(3 * sizeof(ushort), GpuBufferUsage.IndexBuffer));
            Renderer.EnsureCapacity(1);
            Renderer.BeginGroup(Matrix4x4.Identity);
            Renderer.EnqueueRigid(_vertices, _indices, 3, GpuIndexFormat.UInt16, null, 0, Matrix4x4.Identity,
                alphaCutoff: 0f, dissolve: 0f, dissolveComplement: false, renderOrigin: Vector3.Zero);
        }

        internal CoveragePublicationDevice Device { get; }
        internal FakeGpuResourceFactory Factory { get; }
        internal GpuRetireQueue Retired { get; }
        internal RenderResources Resources { get; }
        internal TargetOutlineRenderer Renderer { get; }

        internal (FakePipeline[] Pipelines, FakeResourceSet Composite, FakeTexture Coverage) Draw(RenderResources resources)
        {
            FakeResourceSet? composite = null;
            using var commands = new RecordingGpuCommandList(new NullGpuCommandList()) { CaptureBindings = true };
            commands.UniformWindowsOfSet = set =>
            {
                if (set is FakeResourceSet { Resources.Length: 7 } bindings) composite = bindings;
                return [];
            };
            Renderer.Render(commands, resources, _target, Color.White, 1.25f, 1f,
                pixelated: false, styleIndex: 0, occluded: true);
            var pipelines = commands.Bindings.Select(draw => Assert.IsType<FakePipeline>(draw.Pipeline)).ToArray();
            Assert.Contains(pipelines, pipeline => pipeline.Request?.ProgramId == "outline.rigid-full");
            Assert.Contains(pipelines, pipeline => pipeline.Request?.ProgramId == "outline.rigid-visible");
            var bound = Assert.IsType<FakeResourceSet>(composite);
            return (pipelines, bound, Assert.IsType<FakeTexture>(bound.Bound("FullCoverage")));
        }

        internal void DisposeRenderer()
        {
            Renderer.Dispose();
            _rendererDisposed = true;
        }

        public void Dispose()
        {
            Retired.FlushAll();
            if (!_rendererDisposed) DisposeRenderer();
            _indices.Dispose();
            _vertices.Dispose();
            _target.Dispose();
            _output.Dispose();
            Resources.Dispose();
            Retired.Dispose();
            Device.Dispose();
        }
    }

    static IDisposable Construct(FakeGpuDevice device, GpuRetireQueue retired, bool silhouette) => silhouette
        ? new SilhouetteRenderer(device, OutlineShaderFixtures.SilhouetteOutputs(false, false), retired)
        : new TargetOutlineRenderer(device, CompositeOutputs);

    static IGpuPipeline DrawSilhouette(SilhouetteRenderer renderer, FakeGpuResourceFactory factory)
    {
        using var positions = factory.CreateBuffer(new GpuBufferDescription(
            3 * ModelVertex.SizeInBytes, GpuBufferUsage.VertexBuffer));
        using var normals = factory.CreateBuffer(new GpuBufferDescription(
            9 * sizeof(float), GpuBufferUsage.VertexBuffer));
        using var indices = factory.CreateBuffer(new GpuBufferDescription(3 * sizeof(ushort), GpuBufferUsage.IndexBuffer));
        IGpuPipeline? drawn = null;
        using var commands = new NullGpuCommandList { PipelineBinding = pipeline => drawn = pipeline };
        renderer.EnsureCapacity(1);
        renderer.BeginFrame(Matrix4x4.Identity);
        renderer.Enqueue(positions, normals, indices, 3, GpuIndexFormat.UInt16, 0, Matrix4x4.Identity,
            Color.White, 0.05f);
        renderer.Flush(commands);
        return Assert.IsAssignableFrom<IGpuPipeline>(drawn);
    }
}
