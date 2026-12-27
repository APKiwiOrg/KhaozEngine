using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;
using KhaozEngine.Tests.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public sealed partial class WaterColumnResourceLifecycleTests
{
    [Fact]
    public void EagerWaterReadinessRefusalReleasesThePartialRendererAndAllowsRetry()
    {
        using var device = new FakeGpuDevice();
        using var retired = GpuRetireQueue.CreateFrameCounted(device, 3);
        var factory = (FakeGpuResourceFactory)device.Factory;
        var output = new GpuOutputDescription(null, GpuPixelFormat.R8G8B8A8UNorm);
        var refusal = new GpuCompiledShaderUnsupportedException(
            GpuCompiledShaderRefusal.CompiledProgramsUnavailable, "water.surface", "", factory.GetType());
        factory.PipelineReadinessFailure = _ => refusal;
        Assert.Same(refusal, Assert.Throws<GpuCompiledShaderUnsupportedException>(() =>
            new WaterRenderer(device, output, retired)));
        Assert.True(Assert.Single(factory.Pipelines).Disposed);
        Assert.True(Assert.Single(factory.ShaderSets).Disposed);
        Assert.NotEmpty(factory.Textures);
        Assert.All(factory.Textures, texture => Assert.True(texture.Disposed));
        Assert.NotEmpty(factory.Buffers);
        Assert.All(factory.Buffers, buffer => Assert.True(buffer.Disposed));

        factory.PipelineReadinessFailure = null;
        using var water = new WaterRenderer(device, output, retired);
        var active = Assert.Single(factory.Pipelines, pipeline => !pipeline.Disposed);
        Assert.True(active.DeviceReady);
        Assert.Equal("water.surface", active.Request!.Value.ProgramId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RefusedNeutralColourUploadDrainsBeforeReleaseAndCanRetry(bool borrowShadows)
    {
        using var device = new FakeGpuDevice();
        using var targets = new RenderResources(device, 96, 64, false);
        using var retired = GpuRetireQueue.CreateFrameCounted(device, 3);
        using var atlas = new FakeTexture(1, 1, 1, 1, GpuPixelFormat.R32Float);
        using var sampler = new FakeSampler();
        using var uniforms = new FakeBuffer(1024);
        var shadows = borrowShadows ? ((IGpuTexture)atlas, (IGpuSampler)sampler, (IGpuBuffer)uniforms)
            : ((IGpuTexture, IGpuSampler, IGpuBuffer)?)null;
        var settings = new WaterSettings { SwellAmplitude = 0 };
        WaterPlane[] planes = [new WaterPlane(0, 0, 0, 5)];
        var frame = new FramePrepare(settings, planes, 0);
        var refusal = new InvalidOperationException();
        FakeTexture? refused = null;
        bool drained = false, releasedAfterDrain = false;
        var factory = (FakeGpuResourceFactory)device.Factory;
        using var borrowed = borrowShadows ? CreateRenderer() : null;
        borrowed?.PrepareFrame(frame);
        device.OnWaitForIdle = () => drained = true;
        device.OnTextureUpload = (texture, _) =>
        {
            if (texture is not FakeTexture { Width: 1, Height: 1, Format: GpuPixelFormat.R8G8B8A8UNorm } candidate)
                return;
            refused = candidate;
            candidate.OnDispose = () => releasedAfterDrain = drained;
            throw refusal;
        };

        var failure = borrowShadows
            ? Assert.Throws<InvalidOperationException>(() =>
                borrowed!.PrepareOpticsFrame(targets, new FramePrepare(settings, planes, 0)))
            : Assert.Throws<InvalidOperationException>(() => CreateRenderer());
        Assert.Same(refusal, failure);
        Assert.True(Assert.IsType<FakeTexture>(refused).Disposed);
        Assert.True(releasedAfterDrain);
        if (borrowed is not null)
        {
            Assert.Same(atlas, borrowed.ColumnShadows.ShadowAtlas);
            Assert.Same(sampler, borrowed.ColumnShadows.ShadowSampler);
            Assert.Same(uniforms, borrowed.ColumnShadows.FrameUniforms);
            Assert.False(atlas.Disposed);
            Assert.False(sampler.Disposed);
            Assert.False(uniforms.Disposed);
        }

        device.OnTextureUpload = null;
        using var standalone = borrowShadows ? null : CreateRenderer();
        var retry = borrowed ?? standalone!;
        retry.PrepareFrame(frame);
        retry.PrepareOpticsFrame(targets, frame);
        var set = Assert.Single(factory.ResourceSets, entry => entry.Resources.Length == 17);
        var live = Assert.IsType<FakeTexture>(set.Bound("ColumnSceneColor"));
        Assert.NotSame(refused, live);
        Assert.False(live.Disposed);

        WaterRenderer CreateRenderer() => new(device, targets.ColorDepthFB.Outputs, retired, columnShadows: shadows);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FailedNeutralColourSetupDrainKeepsTheUnpublishedTexturesUntilQueueFlush(bool borrowShadows)
    {
        using var device = new OpenListTrackingGpuDevice { TrackTextureSetup = true };
        using var retired = GpuRetireQueue.Create(device, frameDelay: 1);
        using var atlas = new FakeTexture(1, 1, 1, 1, GpuPixelFormat.R32Float);
        using var sampler = new FakeSampler();
        using var uniforms = new FakeBuffer(1024);
        using var borrowed = borrowShadows ? new WaterColumnBindings(device, retired, (atlas, sampler, uniforms)) : null;
        var uploadRefusal = new InvalidOperationException();
        device.OnTextureUpload = (texture, _) =>
        {
            if (texture.Format == GpuPixelFormat.R8G8B8A8UNorm) throw uploadRefusal;
        };
        device.BeforeWaitForIdle = () => throw new InvalidOperationException();
        try
        {
            var actual = borrowShadows
                ? Assert.Throws<InvalidOperationException>(() => borrowed!.SceneColor)
                : Assert.Throws<InvalidOperationException>(() => new WaterColumnBindings(device, retired));
            Assert.Same(uploadRefusal, actual);
        }
        finally { device.BeforeWaitForIdle = null; }

        var pending = device.PendingTextureSetup.ToArray();
        Assert.Contains(pending, texture => texture.Format == GpuPixelFormat.R8G8B8A8UNorm);
        Assert.All(pending, texture => Assert.False(texture.Disposed));
        if (!borrowShadows) Assert.True(Assert.Single(device.Resources.Samplers).Disposed);
        retired.FlushAll();
        Assert.Empty(device.PendingTextureSetup);
        Assert.All(pending, texture => Assert.True(texture.Disposed));
        Assert.False(device.SetupReferencedDisposedTexture);

        if (borrowed is not null)
        {
            device.OnTextureUpload = null;
            Assert.Equal(GpuPixelFormat.R8G8B8A8UNorm, borrowed.SceneColor.Format);
            Assert.Same(atlas, borrowed.ShadowAtlas);
            Assert.False(atlas.Disposed);
            device.WaitForIdle();
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FailedStandaloneWaterConstructionReleasesRetiredNeutralColour(bool outerDrainSucceeds)
    {
        using var device = new OpenListTrackingGpuDevice { TrackTextureSetup = true };
        var uploadRefusal = new InvalidOperationException();
        var drainRefusal = new InvalidOperationException();
        FakeTexture? neutral = null;
        device.OnTextureUpload = (texture, _) =>
        {
            if (texture.Format != GpuPixelFormat.R8G8B8A8UNorm) return;
            neutral = device.PendingTextureSetup[^1];
            // Both inner drains refuse, so only the outer construction scope's drain can clear the pending setup.
            device.BeforeWaitForIdle = () =>
            {
                if (outerDrainSucceeds && device.Resources.Samplers.Any(sampler => sampler.Disposed))
                    device.BeforeWaitForIdle = null;
                else
                    throw drainRefusal;
            };
            throw uploadRefusal;
        };

        Assert.Same(uploadRefusal, Assert.Throws<InvalidOperationException>(() =>
            new WaterRenderer(device, new(null, GpuPixelFormat.R8G8B8A8UNorm))));
        Assert.True(Assert.IsType<FakeTexture>(neutral).Disposed);
        Assert.All(device.Resources.Textures, texture => Assert.True(texture.Disposed));
        if (outerDrainSucceeds)
        {
            Assert.Empty(device.PendingTextureSetup);
            Assert.False(device.SetupReferencedDisposedTexture);
        }
    }

    [Fact]
    public void BathymetryReleaseFailureStillReleasesNeutralDepthAndCanRetry()
    {
        using var device = new FakeGpuDevice();
        using var targets = new RenderResources(device, 96, 64, false);
        using var retired = GpuRetireQueue.CreateFrameCounted(device, 3);
        var factory = (FakeGpuResourceFactory)device.Factory;
        using var water = new WaterRenderer(device, targets.ColorDepthFB.Outputs, retired);
        var frame = new FramePrepare(new WaterSettings { Bathymetry = new WaterBathymetry(8, 0, 0, 10) },
            [new WaterPlane(0, 0, 0, 5)], 0);
        water.PrepareFrame(frame);
        water.PrepareOpticsFrame(targets, frame);
        var active = Assert.IsType<FakeTexture>(Assert.Single(factory.ResourceSets, set => set.Resources.Length == 17).Bound("BathyTex"));
        var neutral = Assert.Single(factory.Textures, texture => texture.Format == active.Format
            && !texture.IsArray && texture.Width == 1 && texture.Usage == GpuTextureUsage.Sampled);
        var first = new InvalidOperationException();
        var later = new InvalidOperationException();
        var pipeline = Assert.Single(factory.Pipelines);
        bool laterAttempted = false;
        active.OnDispose = () => throw first;
        pipeline.OnDispose = () => { laterAttempted = true; throw later; };
        Exception failure;
        try { failure = Assert.Throws<InvalidOperationException>(water.Dispose); }
        finally
        {
            active.OnDispose = null;
            pipeline.OnDispose = null;
        }
        Assert.Same(first, failure);
        Assert.True(laterAttempted);
        Assert.True(neutral.Disposed);
        Assert.False(active.Disposed);
        water.Dispose();
        Assert.True(active.Disposed);
    }

    [Fact]
    public void FirstProceduralPrepareKeepsSetupResourcesWhenTeardownCannotDrain()
    {
        using var device = new OpenListTrackingGpuDevice { TrackTextureSetup = true };
        using var retired = GpuRetireQueue.CreateFrameCounted(device, 3);
        using var water = new WaterRenderer(device, new(null, GpuPixelFormat.R8G8B8A8UNorm), retired);
        var settings = new WaterSettings { WaveSource = WaterWaveSource.Procedural };
        water.PrepareFrame(new FramePrepare(settings, [new WaterPlane(0, 0, 0, 5)], 0));
        var pending = device.PendingTextureSetup.ToArray();
        var idle = Assert.Single(pending, texture => texture.IsArray);
        var refusal = new InvalidOperationException();
        device.BeforeWaitForIdle = () => throw refusal;
        try { Assert.Same(refusal, Assert.Throws<InvalidOperationException>(water.Dispose)); }
        finally { device.BeforeWaitForIdle = null; }
        Assert.False(idle.Disposed);
        Assert.All(pending, texture => Assert.False(texture.Disposed));
        Assert.NotEmpty(device.Resources.Samplers);
        Assert.All(device.Resources.Samplers, sampler => Assert.True(sampler.Disposed));
        water.Dispose();
        Assert.Empty(device.PendingTextureSetup);
        Assert.True(idle.Disposed);
        Assert.All(pending, texture => Assert.True(texture.Disposed));
        Assert.False(device.SetupReferencedDisposedTexture);
    }

    [Fact]
    public void BoundedDomainReleaseFailureKeepsTheOwnedBufferForRetry()
    {
        using var device = new FakeGpuDevice();
        using var retired = GpuRetireQueue.CreateFrameCounted(device, 3);
        var factory = (FakeGpuResourceFactory)device.Factory;
        using var water = new WaterRenderer(device, new(null, GpuPixelFormat.R8G8B8A8UNorm), retired);
        var surface = new MeshHandle(1);
        water.RegisterBoundedDomain(surface, WaterSurfaceDomain.Encode([Vector2.Zero, Vector2.UnitX, Vector2.UnitY]));
        var domain = Assert.Single(factory.Buffers, buffer => buffer.Usage == GpuBufferUsage.StructuredBufferReadOnly);
        var pipeline = Assert.Single(factory.Pipelines, entry => entry.Request?.Description.ResourceLayouts.Length == 2);
        var refusal = new InvalidOperationException();
        domain.OnDispose = () => throw refusal;
        Assert.Same(refusal, Assert.Throws<InvalidOperationException>(water.Dispose));
        Assert.True(pipeline.Disposed);
        domain.OnDispose = null;
        water.Dispose();
        Assert.True(domain.Disposed);
        Assert.False(water.HasBoundedDomain(surface));
    }

    [Fact]
    public void FreshSceneBorrowsShadowsWithoutWaterAllocationsOrRetirements()
    {
        using var device = new FakeGpuDevice();
        using var scene = new Scene3D(device, new(null, GpuPixelFormat.R8G8B8A8UNorm), renderer: RendererKind.Managed);
        var factory = (FakeGpuResourceFactory)device.Factory;
        Assert.Equal(0, scene.RetiredResourceCount);
        // The construction inventory before M5 (0af218d5b), without standalone column fallbacks, plus the one
        // caustic placeholder texture and sampler a scene that never participates still owns, plus the material
        // sampler and the shared no-glow material params block (#1776).
        Assert.Equal((20, 33, 6), (factory.Textures.Count, factory.Buffers.Count, factory.SamplerCreateCount));
        var water = scene.WaterShadowBindingsForTests;
        var model = scene.ModelShadowBindingsForTests;
        Assert.Same(model.Atlas, water.Atlas);
        Assert.Same(model.Sampler, water.Sampler);
        Assert.Same(model.FrameUniforms, water.FrameUniforms);
        scene.DisposeWaterForTests();
        Assert.False(Assert.IsType<FakeTexture>(model.Atlas).Disposed);
        Assert.False(Assert.IsType<FakeBuffer>(model.FrameUniforms).Disposed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EmptyFramesDoNotCreateOrUploadWaterColumnResources(bool viewportPrepared)
    {
        using var device = new FakeGpuDevice();
        using var scene = new Scene3D(device, new(null, GpuPixelFormat.R8G8B8A8UNorm), renderer: RendererKind.Managed);
        scene.Post.Starfield = false;
        scene.Post.RenderScale = RenderScale.MatchViewport;
        var uploads = new List<IGpuTexture>();
        device.OnTextureUpload = (texture, _) => uploads.Add(texture);
        scene.Begin();
        if (viewportPrepared) scene.PrepareFrame(96, 64);
        else scene.PrepareFrame();
        Assert.Null(scene.WaterColumnColorTextureForTests);
        using var commands = new RecordingGpuCommandList(new NullGpuCommandList());
        var factory = (FakeGpuResourceFactory)device.Factory;
        using var target = factory.CreateFramebuffer(null, scene.ResolvedDepthTarget);
        scene.RenderInternal(commands, 96, 64, target);
        Assert.Null(scene.WaterColumnColorTextureForTests);
        Assert.Empty(uploads);
        Assert.Empty(commands.TextureCopies);
        Assert.Equal(default, scene.WaterColumnLightDiagnostics);
    }

    [Fact]
    public void StandaloneWaterDrawsWithAndDisposesItsOwnedNeutralFallbacks()
    {
        using var device = new FakeGpuDevice();
        using var targets = new RenderResources(device, 96, 64, false);
        using var retired = GpuRetireQueue.CreateFrameCounted(device, 3);
        var uploads = new List<(IGpuTexture Texture, byte[] Data)>();
        device.OnTextureUpload = (texture, data) => uploads.Add((texture, data));
        using var water = new WaterRenderer(device, targets.ColorDepthFB.Outputs, retired);
        using var commands = new RecordingGpuCommandList(new NullGpuCommandList());
        WaterTestFrames.Draw(water, commands, targets, [new WaterPlane(0f, 0f, 0f, 5f)],
            new WaterSettings { SwellAmplitude = 0f, WaterColumnLight = true }, new Vector3(0f, 100f, 0f));
        Assert.Single(commands.IndexedDraws);
        var factory = (FakeGpuResourceFactory)device.Factory;
        FakeResourceSet set = Assert.Single(factory.ResourceSets, s => s.Resources.Length == 17);
        var atlas = Assert.IsType<FakeTexture>(set.Resources[12]);
        var frame = Assert.IsType<FakeBuffer>(set.Resources[14]);
        var color = Assert.IsType<FakeTexture>(set.Resources[15]);
        Assert.Equal(BitConverter.GetBytes(1f), Assert.Single(uploads, u => ReferenceEquals(atlas, u.Texture)).Data);
        Assert.Equal(new byte[4], Assert.Single(uploads, u => ReferenceEquals(color, u.Texture)).Data);
        Assert.Equal(1024u, frame.SizeInBytes);
        Assert.Equal(0, retired.PendingCount);
        water.Dispose();
        Assert.True(atlas.Disposed);
        Assert.True(frame.Disposed);
        Assert.True(color.Disposed);
    }
}
