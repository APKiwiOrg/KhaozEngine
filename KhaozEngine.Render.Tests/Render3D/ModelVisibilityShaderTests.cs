using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;
using KhaozEngine.Tests.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public sealed class ModelVisibilityShaderTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void TrySelectEvaluatesFallbackOnlyWithoutVisibility(bool motion, bool visibility)
    {
        using var device = new FakeGpuDevice();
        using var shaders = new ModelVisibilityShaders();
        using var fallback = new FakeShaderSet("fallback vertex", "fallback fragment");
        string fragment = motion ? ShaderSources.SilhouetteMotionFrag : ShaderSources.SilhouetteFrag;
        int fallbackCalls = 0;

        IGpuShaderSet Fallback()
        {
            fallbackCalls++;
            return fallback;
        }
        IGpuShaderSet selected = shaders.TrySelect(device.Factory, TemporalVisibilityLayoutTests.Layout(motion, visibility),
            ShaderSources.SilhouetteVert, fragment, preserve: true, out IGpuShaderSet visibilityShaders)
            ? visibilityShaders : Fallback();

        Assert.Equal(visibility ? 0 : 1, fallbackCalls);
        if (visibility) Assert.NotSame(fallback, selected);
        else Assert.Same(fallback, selected);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SelectingFallbackUsesTheOwnersRetirementPolicy(bool releaseOnFallback)
    {
        using var device = new FakeGpuDevice();
        using ModelVisibilityShaders shaders = releaseOnFallback ? new() : new(releaseOnFallback: false);
        using var fallback = new FakeShaderSet("fallback vertex", "fallback fragment");
        IGpuShaderSet Select(bool visibility) => shaders.TrySelect(device.Factory,
            TemporalVisibilityLayoutTests.Layout(motion: true, visibility), ShaderSources.SilhouetteVert,
            ShaderSources.SilhouetteMotionFrag, preserve: true, out IGpuShaderSet selectedShaders)
            ? selectedShaders : fallback;

        var visibilityShaders = Assert.IsType<FakeShaderSet>(Select(visibility: true));
        Assert.Same(visibilityShaders, Select(visibility: true));
        Assert.False(visibilityShaders.Disposed);
        Assert.Same(fallback, Select(visibility: false));
        Assert.Equal(releaseOnFallback, visibilityShaders.Disposed);
        shaders.Dispose();
        Assert.True(visibilityShaders.Disposed);
        Assert.False(fallback.Disposed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TransparentRenderersOnlyHoldMotionFallbackWithoutVisibility(bool visibility)
    {
        using var device = new FakeGpuDevice();
        GpuOutputDescription outputs = TemporalVisibilityLayoutTests.Layout(motion: true, visibility);
        using var retired = GpuRetireQueue.CreateFrameCounted(device, frameDelay: 1);
        using var silhouettes = new SilhouetteRenderer(device, outputs, retired);
        using var billboards = new TexturedBillboardRenderer(device, outputs, retired);
        using var overlays = new OverlayMeshRenderer(device, outputs, retired);
        using var trails = new TrailRenderer(device, outputs, retired);
        using var beams = new BeamRenderer(device, outputs, retired);

        Assert.Equal(!visibility, silhouettes.HoldsMotionShadersForTests);
        Assert.Equal(!visibility, billboards.HoldsMotionShadersForTests);
        Assert.Equal(!visibility, overlays.HoldsMotionShadersForTests);
        Assert.Equal(!visibility, trails.HoldsMotionShadersForTests);
        Assert.Equal(!visibility, beams.HoldsMotionShadersForTests);
    }
}
