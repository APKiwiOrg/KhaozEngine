using System;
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
    public void CausticReadinessRefusalReleasesThePartialRendererAndAllowsRetry()
    {
        using var device = new FakeGpuDevice();
        using var retired = GpuRetireQueue.CreateFrameCounted(device, 3);
        var factory = (FakeGpuResourceFactory)device.Factory;
        var refusal = new GpuCompiledShaderUnsupportedException(
            GpuCompiledShaderRefusal.CompiledProgramsUnavailable, "water.caustic-sheet", "", factory.GetType());
        factory.PipelineReadinessFailure = description => description.VertexLayouts.Count == 1 ? refusal : null;

        Assert.Same(refusal, Assert.Throws<GpuCompiledShaderUnsupportedException>(() =>
            new WaterCausticRenderer(device, retired)));
        Assert.NotEmpty(factory.Pipelines);
        Assert.All(factory.Pipelines, pipeline =>
        {
            Assert.True(pipeline.Disposed);
            Assert.True(Assert.IsType<FakeResourceLayout>(
                Assert.Single(pipeline.Request!.Value.Description.ResourceLayouts)).Disposed);
        });
        Assert.NotEmpty(factory.ShaderSets);
        Assert.All(factory.ShaderSets, shaders => Assert.True(shaders.Disposed));
        Assert.DoesNotContain(factory.ResourceSets, set => !set.Disposed);
        Assert.DoesNotContain(factory.Buffers, buffer => !buffer.Disposed);

        factory.PipelineReadinessFailure = null;
        using var caustics = new WaterCausticRenderer(device, retired);
        Assert.True(caustics.EnsureLayers(1));
        var active = Assert.Single(factory.Pipelines, pipeline =>
            !pipeline.Disposed && pipeline.Request?.ProgramId == "water.caustic-sheet");
        Assert.True(active.DeviceReady);
        Assert.NotNull(caustics.MapTexture);
    }

    [Fact]
    public void CausticReleaseFailureKeepsFailedHandlesForRetryAndFreesTheRest()
    {
        using var device = new FakeGpuDevice();
        using var retired = GpuRetireQueue.CreateFrameCounted(device, 3);
        var factory = (FakeGpuResourceFactory)device.Factory;
        using var caustics = new WaterCausticRenderer(device, retired);
        Assert.True(caustics.EnsureLayers(1));
        var sheetSet = Assert.Single(factory.ResourceSets, set => set.Resources.Length == 3);
        var field = Assert.IsType<FakeTexture>(caustics.FieldTexture);
        var map = Assert.IsType<FakeTexture>(caustics.MapTexture);
        var first = new InvalidOperationException();
        var later = new InvalidOperationException();
        sheetSet.OnDispose = () => throw first;
        map.OnDispose = () => throw later;
        Exception failure;
        try { failure = Assert.Throws<InvalidOperationException>(caustics.Dispose); }
        finally
        {
            sheetSet.OnDispose = null;
            map.OnDispose = null;
        }
        Assert.Same(first, failure);
        Assert.False(sheetSet.Disposed);
        Assert.False(map.Disposed);
        Assert.True(field.Disposed);
        Assert.All(factory.Pipelines, pipeline => Assert.True(pipeline.Disposed));
        caustics.Dispose();
        Assert.True(sheetSet.Disposed);
        Assert.True(map.Disposed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RefusedCausticAtlasGrowthKeepsTheWorkingSetsAndReleasesTheCandidate(bool failFramebufferRelease)
    {
        using var device = new FakeGpuDevice();
        using var retired = GpuRetireQueue.CreateFrameCounted(device, 3);
        var factory = (FakeGpuResourceFactory)device.Factory;
        using var caustics = new WaterCausticRenderer(device, retired);
        Assert.True(caustics.EnsureLayers(1));
        var workingField = Assert.IsType<FakeTexture>(caustics.FieldTexture);
        var workingMap = Assert.IsType<FakeTexture>(caustics.MapTexture);
        var workingSet = Assert.Single(factory.ResourceSets, set => set.Resources.Length == 3);
        var refusal = new InvalidOperationException();
        var cleanup = new InvalidOperationException();
        FakeTexture? rejectedMap = null;
        FakeFramebuffer? rejectedFramebuffer = null;
        bool drained = false, fieldReleasedAfterDrain = false;
        device.OnWaitForIdle = () => drained = true;
        factory.ResourceSetCreationFailure = description =>
        {
            if (description.Resources.Length != 3) return null;
            rejectedMap = Assert.Single(factory.Textures,
                texture => texture.Width == workingMap.Width * 2 && texture.Height == workingMap.Height);
            rejectedFramebuffer = Assert.Single(factory.Framebuffers,
                framebuffer => ReferenceEquals(Assert.Single(framebuffer.Colour), rejectedMap));
            var fieldCandidate = Assert.Single(factory.Textures,
                texture => texture.Width == workingField.Width * 2 && texture.Height == workingField.Height);
            fieldCandidate.OnDispose = () => fieldReleasedAfterDrain = drained;
            if (failFramebufferRelease) rejectedFramebuffer.OnDispose = () => throw cleanup;
            else rejectedMap.OnDispose = () => throw cleanup;
            return refusal;
        };
        try { Assert.Same(refusal, Assert.Throws<InvalidOperationException>(() => caustics.EnsureLayers(2))); }
        finally
        {
            if (rejectedMap is not null) rejectedMap.OnDispose = null;
            if (rejectedFramebuffer is not null) rejectedFramebuffer.OnDispose = null;
        }

        var rejectedField = Assert.Single(factory.Textures,
            texture => texture.Width == workingField.Width * 2 && texture.Height == workingField.Height);
        Assert.True(rejectedField.Disposed);
        Assert.True(fieldReleasedAfterDrain);
        Assert.Same(workingField, caustics.FieldTexture);
        Assert.Same(workingMap, caustics.MapTexture);
        Assert.False(workingSet.Disposed);
        Assert.False(workingField.Disposed);
        Assert.False(workingMap.Disposed);

        factory.ResourceSetCreationFailure = null;
        Assert.True(caustics.EnsureLayers(2));
        Assert.NotSame(workingMap, caustics.MapTexture);
        Assert.False(workingMap.Disposed);
        caustics.Dispose();
        Assert.True(Assert.IsType<FakeTexture>(rejectedMap).Disposed);
        Assert.True(Assert.IsType<FakeFramebuffer>(rejectedFramebuffer).Disposed);
    }

    [Fact]
    public void RefusedCausticSlotGrowthLeavesWorkingDrawsAndRetainsFailedCandidateForRelease()
    {
        using var device = new FakeGpuDevice();
        using var retired = GpuRetireQueue.CreateFrameCounted(device, 3);
        var factory = (FakeGpuResourceFactory)device.Factory;
        using var caustics = new WaterCausticRenderer(device, retired);
        using var commands = new RecordingGpuCommandList(new NullGpuCommandList())
            { CaptureBindings = true, CaptureInstancedBindings = true };
        Assert.True(caustics.EnsureLayers(1));

        var settings = new WaterSettings { UnderwaterCaustics = true };
        var plan = new WaterCausticPlan();
        WaterPlane[] oneBody = [new(0f, 0f, 0f, 1f)];
        WaterPlane[] fiveBodies = [.. oneBody, new(-6f, 0f, 0f, 1f), new(-3f, 0f, 0f, 1f),
            new(3f, 0f, 0f, 1f), new(6f, 0f, 0f, 1f)];
        Record(oneBody);
        var workingSet = Assert.IsType<FakeResourceSet>(Assert.Single(commands.Bindings).Sets[0].Set);
        var workingBuffer = Assert.IsType<FakeBuffer>(Assert.IsType<GpuBufferRange>(workingSet.Resources[0]).Buffer);

        var refusal = new InvalidOperationException();
        var cleanup = new InvalidOperationException();
        FakeBuffer? rejectedBuffer = null;
        factory.ResourceSetCreationFailure = description =>
        {
            if (description.Resources.Length != 3) return null;
            rejectedBuffer = Assert.IsType<FakeBuffer>(Assert.IsType<GpuBufferRange>(description.Resources[0]).Buffer);
            Assert.NotSame(workingBuffer, rejectedBuffer);
            rejectedBuffer.OnDispose = () => throw cleanup;
            return refusal;
        };
        try { Assert.Same(refusal, Assert.Throws<InvalidOperationException>(() => Record(fiveBodies))); }
        finally
        {
            factory.ResourceSetCreationFailure = null;
            if (rejectedBuffer is not null) rejectedBuffer.OnDispose = null;
        }
        var rejected = Assert.IsType<FakeBuffer>(rejectedBuffer);
        Assert.False(rejected.Disposed);

        Record(oneBody);
        Assert.Same(workingSet, Assert.Single(commands.Bindings).Sets[0].Set);
        Assert.False(workingSet.Disposed);
        Assert.False(workingBuffer.Disposed);

        Record(fiveBodies);
        Assert.Contains(commands.Bindings, binding => binding.Sets[0].DynamicOffset >= workingBuffer.SizeInBytes);
        caustics.Dispose();
        Assert.True(rejected.Disposed);

        void Record(WaterPlane[] planes)
        {
            plan.Build(planes, settings, -Vector3.UnitY, new Vector3(0f, 10f, 0f), -Vector3.UnitY,
                Matrix4x4.Identity, orthographic: true, renderOrigin: Vector3.Zero);
            commands.Clear();
            caustics.Record(commands, plan, planes, settings, -Vector3.UnitY, 0f, Vector3.Zero);
        }
    }
}
