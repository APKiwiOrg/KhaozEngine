using System;
using KhaozEngine.Gpu;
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

    [Fact]
    public void RefusedCausticAtlasGrowthKeepsTheWorkingSetsAndReleasesTheCandidate()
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
        bool drained = false, fieldReleasedAfterDrain = false;
        device.OnWaitForIdle = () => drained = true;
        factory.ResourceSetCreationFailure = description =>
        {
            if (description.Resources.Length != 3) return null;
            rejectedMap = Assert.Single(factory.Textures,
                texture => texture.Width == workingMap.Width * 2 && texture.Height == workingMap.Height);
            var fieldCandidate = Assert.Single(factory.Textures,
                texture => texture.Width == workingField.Width * 2 && texture.Height == workingField.Height);
            fieldCandidate.OnDispose = () => fieldReleasedAfterDrain = drained;
            rejectedMap.OnDispose = () => throw cleanup;
            return refusal;
        };
        try { Assert.Same(refusal, Assert.Throws<InvalidOperationException>(() => caustics.EnsureLayers(2))); }
        finally { if (rejectedMap is not null) rejectedMap.OnDispose = null; }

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
    }
}
