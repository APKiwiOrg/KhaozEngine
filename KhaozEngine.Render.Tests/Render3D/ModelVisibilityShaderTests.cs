using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Rendering;
using KhaozEngine.Tests.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public sealed class ModelVisibilityShaderTests
{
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
