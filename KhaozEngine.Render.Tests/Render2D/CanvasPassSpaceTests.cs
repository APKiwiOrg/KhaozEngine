using System.Numerics;
using KhaozEngine.Render2D.Internal;
using KhaozEngine.Windowing;
using Xunit;

namespace KhaozEngine.Tests.Render2D;

public sealed class CanvasPassSpaceTests
{
    [Fact]
    public void TheCoordinateBasisUsesTheDesignLetterboxInDevicePixels()
    {
        var viewport = new DesignViewport(1920, 1080);
        viewport.Update(1600, 1200);
        CanvasPassSpace space = CanvasPassSpace.FromProjection(viewport.GetClipProjection(1600, 1200), viewport, 1600, 1200);
        Assert.Equal(new Vector2(viewport.ScaleX, viewport.ScaleY), space.Scale);
        Assert.Equal(new Vector2(viewport.OffsetX, viewport.OffsetY), space.Offset);
        Assert.True(space.Transform.IsIdentity);
    }

    [Fact]
    public void PerspectiveRefusesTheCanvasSpaceWithAReason()
    {
        var control = Matrix4x4.CreateOrthographicOffCenter(0, 100, 100, 0, -1, 1);
        Assert.True(CanvasPassSpace.FromProjection(control, null, 100, 100).Transform.IsIdentity);
        var perspective = control;
        perspective.M14 = 0.01f;
        var error = Assert.Throws<CanvasPassException>(() => CanvasPassSpace.FromProjection(perspective, null, 100, 100));
        Assert.Equal(CanvasPassRefusal.NonAffineProjection, error.Reason);
    }
}
