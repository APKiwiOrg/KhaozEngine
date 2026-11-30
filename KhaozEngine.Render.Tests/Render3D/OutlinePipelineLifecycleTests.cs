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
        var factory = (FakeGpuResourceFactory)device.Factory;
        var failure = new InvalidOperationException();
        factory.PipelineReadinessFailure = _ => failure;

        Assert.Same(failure, Assert.Throws<InvalidOperationException>(() => Construct(device, silhouette)));
        Assert.All(factory.ShaderSets, shaders => Assert.True(shaders.Disposed));
        Assert.True(Assert.Single(factory.Pipelines).Disposed);
        Assert.All(factory.ResourceSets, set => Assert.True(set.Disposed));
        Assert.All(factory.Textures, texture => Assert.True(texture.Disposed));

        factory.PipelineReadinessFailure = null;
        using var renderer = Construct(device, silhouette);
        Assert.True(Assert.Single(factory.Pipelines, pipeline => !pipeline.Disposed).DeviceReady);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PartialConstructionReleasesEarlierShaderSets(bool silhouette)
    {
        using var device = new FakeGpuDevice();
        var factory = (FakeGpuResourceFactory)device.Factory;
        if (silhouette)
            factory.ResourceLayoutCreationFailure = _ => new InvalidOperationException();
        else
            factory.ThrowOnShaderCreate = 4;

        Assert.Throws<InvalidOperationException>(() => Construct(device, silhouette));
        Assert.NotEmpty(factory.ShaderSets);
        Assert.All(factory.ShaderSets, shaders => Assert.True(shaders.Disposed));

        factory.ResourceLayoutCreationFailure = null;
        factory.ThrowOnShaderCreate = 0;
        using var renderer = Construct(device, silhouette);
        Assert.True(Assert.Single(factory.Pipelines).DeviceReady);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARefusedSilhouetteReplacementLeavesTheWorkingDrawAndDefersTheCandidate(bool visibility)
    {
        using var device = new FakeGpuDevice();
        var factory = (FakeGpuResourceFactory)device.Factory;
        using var retired = GpuRetireQueue.CreateFrameCounted(device, frameDelay: 1);
        using var renderer = new SilhouetteRenderer(device, OutlineShaderFixtures.SilhouetteOutputs(false, false));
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
    public void RefusedMaskReadinessKeepsTheEagerSetsAndLetsTheSameGenerationRetry()
    {
        using var device = new FakeGpuDevice();
        var factory = (FakeGpuResourceFactory)device.Factory;
        using var resources = new RenderResources(device, 64, 64, hdrColor: false);
        using var output = factory.CreateTexture(GpuTextureDescription.Texture2D(
            64, 64, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget));
        using var target = factory.CreateFramebuffer(null, output);
        using var renderer = new TargetOutlineRenderer(device, target.Outputs);
        var eager = factory.ShaderSets.ToArray();
        using var vertices = factory.CreateBuffer(new GpuBufferDescription(
            3 * ModelVertex.SizeInBytes, GpuBufferUsage.VertexBuffer));
        using var indices = factory.CreateBuffer(new GpuBufferDescription(3 * sizeof(ushort), GpuBufferUsage.IndexBuffer));
        using var commands = new NullGpuCommandList();
        renderer.EnsureCapacity(1);
        renderer.BeginGroup(Matrix4x4.Identity);
        renderer.EnqueueRigid(vertices, indices, 3, GpuIndexFormat.UInt16, null, 0, Matrix4x4.Identity,
            alphaCutoff: 0f, dissolve: 0f, dissolveComplement: false, renderOrigin: Vector3.Zero);
        var failure = new InvalidOperationException();
        factory.PipelineReadinessFailure = description => description.Outputs.Colour.Length == 2 ? failure : null;

        void Render() => renderer.Render(commands, resources, target, Color.White, 1.25f, 1f,
            pixelated: false, styleIndex: 0, occluded: true);

        Assert.Same(failure, Assert.Throws<InvalidOperationException>(Render));
        var refusedMasks = factory.Pipelines.Where(p => eager.Contains(p.Request?.Description.ShaderSet)
            && p.Request?.Description.ResourceLayouts.Length == 3).ToArray();
        Assert.NotEmpty(refusedMasks);
        Assert.All(refusedMasks, pipeline => Assert.True(pipeline.Disposed));
        Assert.All(eager, set => Assert.False(set.Disposed));

        factory.PipelineReadinessFailure = null;
        commands.PipelineBinding = pipeline => Assert.True(Assert.IsType<FakePipeline>(pipeline).DeviceReady);
        Render();
    }

    static IDisposable Construct(FakeGpuDevice device, bool silhouette) => silhouette
        ? new SilhouetteRenderer(device, OutlineShaderFixtures.SilhouetteOutputs(false, false))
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
